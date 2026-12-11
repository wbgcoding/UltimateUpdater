using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Gradle's downloaded distributions (<c>wrapper\dists\&lt;name&gt;\&lt;hash&gt;</c>) go as whole hash folders or not at
/// all: a half-emptied distribution (its jars gone, its <c>.ok</c> marker still there) makes the wrapper believe it is
/// complete and fail. A hash folder is left alone when any file in it is inside the age window or a daemon of its
/// version logged within it (using a distribution touches none of its files), and every one is left alone while a
/// Gradle daemon of this profile runs (it may be about to use a distribution).
/// </summary>
internal static class GradleDistributions
{
    /// <summary>Test seam for the daemon check. Per async flow; null looks at the real processes.</summary>
    internal static readonly AsyncLocal<bool?> DaemonRunningForTest = new();

    /// <summary>True when <paramref name="root"/> is the distributions folder the catalogue named (same spelling, case aside).</summary>
    internal static bool IsDistributionsRoot(string root, string distributions) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(distributions),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>The hash folders below <paramref name="distributions"/> that must stay: all of them while a daemon runs,
    /// otherwise the ones with a file inside the age window, a daemon log of the same version inside it, or one that
    /// cannot be judged.</summary>
    internal static IReadOnlyList<string> FindKeptFolders(
        string distributions, string gradleHome, TimeSpan minAge, DateTime nowUtc)
    {
        List<string> units;
        try
        {
            units = [];
            foreach (var named in Directory.EnumerateDirectories(distributions))
            {
                if (IsLink(named))
                    continue;

                units.AddRange(Directory.EnumerateDirectories(named).Where(unit => !IsLink(unit)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be listed cannot be judged: leave all of it alone.
            return [distributions];
        }

        if (DaemonRunning(gradleHome))
            return units;

        var cutoff = nowUtc - minAge;
        var activeVersions = VersionsWithRecentDaemonLog(gradleHome, cutoff);
        if (activeVersions is null)
            return units;

        return [.. units.Where(unit =>
            activeVersions.Contains(VersionOfDistribution(Path.GetFileName(Path.GetDirectoryName(unit))))
            || HoldsRecentFile(unit, cutoff))];
    }

    /// <summary>The Gradle version a distribution folder (<c>gradle-8.5-bin</c>, <c>gradle-8.5-all</c>) stands for:
    /// the part between the <c>gradle-</c> prefix and the <c>-bin</c> or <c>-all</c> suffix; the name as it is when it
    /// does not follow that pattern (such a name then matches no daemon folder).</summary>
    internal static string VersionOfDistribution(string? distributionName)
    {
        var name = distributionName ?? string.Empty;
        if (name.StartsWith("gradle-", StringComparison.OrdinalIgnoreCase))
            name = name["gradle-".Length..];

        foreach (var suffix in new[] { "-bin", "-all" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return name[..^suffix.Length];
        }

        return name;
    }

    /// <summary>
    /// The Gradle versions whose daemon log (<c>daemon\&lt;version&gt;\daemon-*.out.log</c>) was written within the
    /// cutoff: using a distribution touches none of its own files, but the daemon of that version logs while it works,
    /// so such a version is in use even when it was downloaded long ago. Null when the daemon folder cannot be read
    /// (the caller then keeps every distribution).
    /// </summary>
    private static HashSet<string>? VersionsWithRecentDaemonLog(string gradleHome, DateTime cutoffUtc)
    {
        var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var daemons = Path.Combine(gradleHome, "daemon");
            if (!Directory.Exists(daemons))
                return versions;

            foreach (var versionFolder in Directory.EnumerateDirectories(daemons))
            {
                if (IsLink(versionFolder))
                    continue;

                foreach (var log in Directory.EnumerateFiles(versionFolder, "daemon-*.out.log"))
                {
                    if (File.GetLastWriteTimeUtc(log) >= cutoffUtc)
                    {
                        versions.Add(Path.GetFileName(versionFolder));
                        break;
                    }
                }
            }

            return versions;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsLink(string directory)
    {
        try
        {
            return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool HoldsRecentFile(string unit, DateTime cutoffUtc)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };

            var stamps = new FileSystemEnumerable<(DateTime Created, DateTime Written)>(
                unit,
                static (ref FileSystemEntry entry) => (entry.CreationTimeUtc.UtcDateTime, entry.LastWriteTimeUtc.UtcDateTime),
                options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
            };

            return stamps.Any(stamp => CleanupService.IsTooNew(stamp.Created, stamp.Written, cutoffUtc));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// True while a Gradle daemon of the profile's Gradle home is alive: its log <c>daemon-&lt;pid&gt;.out.log</c> names a
    /// process that is a Java runtime now. A log of a dead daemon, or one whose number a Java program reuses, only makes
    /// the check cautious. A daemon folder that cannot be read counts as a running daemon.
    /// </summary>
    internal static bool DaemonRunning(string gradleHome)
    {
        if (DaemonRunningForTest.Value is { } forced)
            return forced;

        try
        {
            var daemons = Path.Combine(gradleHome, "daemon");
            if (!Directory.Exists(daemons))
                return false;

            foreach (var log in Directory.EnumerateFiles(daemons, "daemon-*.out.log", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(log));
                if (int.TryParse(name["daemon-".Length..], out var pid) && IsJavaProcess(pid))
                    return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsJavaProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName.StartsWith("java", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
