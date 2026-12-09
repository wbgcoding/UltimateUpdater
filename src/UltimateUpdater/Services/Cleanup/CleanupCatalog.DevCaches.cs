using System.IO;

namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupCatalog
{
    /// <summary>Test seam: whether Docker counts as installed. Per async flow; null looks for its command line tool.</summary>
    internal static readonly AsyncLocal<bool?> DockerInstalledForTest = new();

    /// <summary>Test seam for the <c>CONDA_EXE</c> variable. Per async flow; null reads the environment.</summary>
    internal static readonly AsyncLocal<string?> CondaExeForTest = new();

    /// <summary>How old Gradle's downloaded distributions must be before they are offered: a project that still
    /// uses one reads it on every build, so only the ones nothing has touched for a month go.</summary>
    internal static readonly TimeSpan GradleDistributionMinAge = TimeSpan.FromDays(30);

    /// <summary>How long the cleanup waits for conda to clear its caches; past it conda is left to finish alone.</summary>
    internal static readonly TimeSpan CondaCleanTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The developer caches beyond the package managers of <c>package-caches</c>: Gradle's downloaded jars and
    /// distributions, Maven's local repository and conda's package cache as one row (off by default, "considered":
    /// the next build downloads again), plus Docker's build cache as a row of its own, only when Docker is
    /// installed. conda empties its folder with its own command, Docker has no folder at all.
    /// </summary>
    private static IReadOnlyList<CleanupTarget> DeveloperTargets(string profile) =>
        DeveloperTargets(
            profile, CondaExeForTest.Value ?? Environment.GetEnvironmentVariable("CONDA_EXE"),
            DockerInstalledForTest.Value ?? ProcessRunner.ResolveTrusted("docker") is not null);

    internal static IReadOnlyList<CleanupTarget> DeveloperTargets(string profile, string? condaExe, bool dockerInstalled)
    {
        var gradleDistributions = Path.Combine(profile, ".gradle", "wrapper", "dists");
        var mavenRepository = Path.Combine(profile, ".m2", "repository");
        var directories = new List<string>
        {
            Path.Combine(profile, ".gradle", "caches"),
            gradleDistributions,
            mavenRepository,
        };

        var commands = new Dictionary<string, DirectoryCleanCommand>(StringComparer.OrdinalIgnoreCase);
        if (CondaRoot(profile, condaExe) is { } condaRoot)
        {
            var packages = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(condaRoot, "pkgs")));
            directories.Add(packages);

            // The checked installation's own conda.exe, never one found through PATH, and told which package folder
            // to clean (the variable wins over any .condarc), so the command cannot reach another cache.
            commands[packages] = new DirectoryCleanCommand(
                "conda", Path.Combine(condaRoot, "Scripts", "conda.exe"),
                ["clean", "--all", "--yes"], "conda clean", CondaCleanTimeout)
            {
                FallbackPathOnly = true,
                Environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["CONDA_PKGS_DIRS"] = packages },
            };
        }

        var targets = new List<CleanupTarget>
        {
            new("developer-caches-extra", "CleanupDevCachesExtra", "CleanupDevCachesExtraDesc",
                CleanupKind.Directories, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupDevCachesExtraConsequence")
            {
                MinFileAge = CacheMinFileAge,
                Directories = Existing(directories),
                // What a build installed into Maven's repository on this machine cannot be downloaded again.
                // Gradle's distributions go whole or not at all, and not while a daemon may be using one.
                KeptFolders = root =>
                    MavenLocalArtifacts.IsRepository(root, mavenRepository) ? MavenLocalArtifacts.FindKeptFolders(root)
                    : GradleDistributions.IsDistributionsRoot(root, gradleDistributions)
                        ? GradleDistributions.FindKeptFolders(
                            root, Path.Combine(profile, ".gradle"), GradleDistributionMinAge, DateTime.UtcNow)
                        : [],
                CleanCommands = commands.Where(c => Directory.Exists(c.Key))
                    .ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase),
                DirectoryMinFileAge = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase)
                {
                    [Path.TrimEndingDirectorySeparator(Path.GetFullPath(gradleDistributions))] = GradleDistributionMinAge,
                },
            },
        };

        if (dockerInstalled)
        {
            targets.Add(new CleanupTarget(
                "docker-build-cache", "CleanupDockerBuildCache", "CleanupDockerBuildCacheDesc",
                CleanupKind.DockerBuildCache, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupDockerBuildCacheConsequence"));
        }

        return targets;
    }

    /// <summary>
    /// The folder of the conda installation whose package cache is offered, or null. Read from the folder
    /// <c>CONDA_EXE</c> names (the <c>Scripts\conda.exe</c> inside an installation) or from the usual
    /// <c>miniconda3</c> and <c>anaconda3</c> folders of the profile. A candidate counts only when it is a local
    /// path through no link, has a <c>pkgs</c> folder and is a real installation (<c>conda-meta</c> and
    /// <c>condabin</c>): the variable never names what gets emptied beyond that exact folder.
    /// </summary>
    internal static string? CondaRoot(string profile, string? condaExe)
    {
        var candidates = new List<string>();
        try
        {
            if (!string.IsNullOrWhiteSpace(condaExe) && Path.IsPathFullyQualified(condaExe)
                && Path.GetDirectoryName(condaExe) is { } scripts
                && string.Equals(Path.GetFileName(scripts), "Scripts", StringComparison.OrdinalIgnoreCase)
                && Path.GetDirectoryName(scripts) is { } fromVariable)
            {
                candidates.Add(fromVariable);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // an unusable value is ignored, the profile folders below still apply
        }

        candidates.Add(Path.Combine(profile, "miniconda3"));
        candidates.Add(Path.Combine(profile, "anaconda3"));

        foreach (var candidate in candidates)
        {
            if (!CleanupSafety.IsLocalPathWithoutLinks(candidate))
                continue;

            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            if (Directory.Exists(Path.Combine(full, "pkgs"))
                && Directory.Exists(Path.Combine(full, "conda-meta"))
                && Directory.Exists(Path.Combine(full, "condabin")))
            {
                return full;
            }
        }

        return null;
    }
}
