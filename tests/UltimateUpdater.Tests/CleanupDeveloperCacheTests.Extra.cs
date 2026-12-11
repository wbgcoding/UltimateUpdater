using System.IO;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Tests;

/// <summary>
/// The extra developer caches: Gradle and Maven downloads, conda's package cache (emptied by conda itself) and
/// Docker's build cache (pruned by Docker itself, nothing else of Docker is ever touched).
/// </summary>
public partial class CleanupDeveloperCacheTests
{
    private CleanupTarget ExtraRow(string? condaExe = null) =>
        CleanupCatalog.DeveloperTargets(_profile, condaExe, dockerInstalled: false).Single(t => t.Id == "developer-caches-extra");

    private string MakeConda()
    {
        var root = Folder(_profile, "miniconda3");
        Folder(root, "conda-meta");
        Folder(root, "condabin");
        Folder(root, "pkgs");
        Folder(root, "Scripts");
        File.WriteAllText(Path.Combine(root, "Scripts", "conda.exe"), "x");
        return root;
    }

    // ---- the narrow allow-list in the safety gate ----

    [Fact]
    public void Maven_repository_is_allowed_only_under_the_own_profile()
    {
        var own = Path.Combine(_root, "me");
        var other = Path.Combine(_root, "other");

        Assert.True(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".m2", "repository"), own));
        Assert.True(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".m2", "repository") + Path.DirectorySeparatorChar, own));
        Assert.True(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".gradle", "wrapper", "dists"), own));

        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(other, ".m2", "repository"), own));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".m2", "repository", "org"), own));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".m2"), own));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, "repository"), own));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, "work", ".m2", "repository"), own));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".gradle", "wrapper"), own));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".gradle", "wrapper", "dists", "gradle-8"), own));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".m2", "repository"), string.Empty));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(own, ".m2", "repository"), Path.GetPathRoot(own)!));
    }

    [Fact]
    public void The_real_gate_takes_the_own_maven_repository_and_nothing_else_of_that_name()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        CleanupSafety.IsSafeToEmpty(Path.Combine(profile, ".m2", "repository"), out var own);
        CleanupSafety.IsSafeToEmpty(Path.Combine(profile, ".m2", "repository", "org"), out var below);
        CleanupSafety.IsSafeToEmpty(Path.Combine(profile, "work", "repository"), out var elsewhere);

        // The own folder gets past the name rule (it is refused only when it is not there); nothing near it does.
        Assert.NotEqual("not a temp or cache location", own);
        Assert.Equal("not a temp or cache location", below);
        Assert.Equal("not a temp or cache location", elsewhere);
    }

    [Fact]
    public void The_conda_package_folder_is_allowed_only_inside_a_real_installation()
    {
        var root = MakeConda();
        var stray = Folder(_root, "stray", "pkgs");

        Assert.True(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(root, "pkgs"), _profile));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(stray, _profile));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(root, "pkgs", "x"), _profile));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(root, "envs"), _profile));
        Assert.False(CleanupSafety.IsDeveloperCacheFolder(Path.Combine(Path.GetPathRoot(root)!, "pkgs"), _profile));
    }

    // ---- the catalogue row ----

    [Fact]
    public void The_extra_row_is_considered_off_by_default_and_lists_only_the_folders_that_exist()
    {
        var caches = Folder(_profile, ".gradle", "caches");
        var dists = Folder(_profile, ".gradle", "wrapper", "dists");
        var maven = Folder(_profile, ".m2", "repository");
        var conda = MakeConda();

        var row = ExtraRow();

        Assert.Equal(CleanupKind.Directories, row.Kind);
        Assert.False(row.DefaultEnabled);
        Assert.Equal(CleanupRiskLevel.Considered, row.RiskLevel);
        Assert.False(row.NeedsElevation);
        Assert.Equal(CleanupCatalog.CacheMinFileAge, row.MinFileAge);
        Assert.Equal(
            new[] { caches, dists, maven, Path.Combine(conda, "pkgs") }.Order(StringComparer.OrdinalIgnoreCase),
            row.Directories.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(CleanupGroupKey.Caches, CleanupGroups.For(row));
        Assert.Empty(ExtraRowWithoutAnything().Directories);
    }

    private CleanupTarget ExtraRowWithoutAnything() =>
        CleanupCatalog.DeveloperTargets(Path.Combine(_root, "nobody"), null, dockerInstalled: false)
            .Single(t => t.Id == "developer-caches-extra");

    [Fact]
    public void The_build_cache_of_gradle_stays_with_its_own_row()
    {
        var build = Folder(_profile, ".gradle", "caches", "build-cache-1");
        Folder(_profile, ".gradle", "caches", "modules-2");
        var all = CleanupCatalog.WithDisjointPaths(
        [
            new CleanupTarget("build-tool-cache", "x", "y", CleanupKind.Directories, true, CleanupRiskLevel.Safe, "x") { Directories = [build] },
            ExtraRow(),
        ]);

        Assert.Contains(build, all.Single(t => t.Id == "developer-caches-extra").ExcludedDirectories, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Docker_has_a_row_only_when_it_is_installed()
    {
        Assert.DoesNotContain(CleanupCatalog.DeveloperTargets(_profile, null, false), t => t.Kind == CleanupKind.DockerBuildCache);

        var docker = Assert.Single(CleanupCatalog.DeveloperTargets(_profile, null, true), t => t.Kind == CleanupKind.DockerBuildCache);
        Assert.Equal("docker-build-cache", docker.Id);
        Assert.False(docker.DefaultEnabled);
        Assert.False(docker.NeedsElevation);
        Assert.Equal(CleanupRiskLevel.Considered, docker.RiskLevel);
        Assert.Equal(CleanupGroupKey.Caches, CleanupGroups.For(docker));
        Assert.Empty(docker.Directories);
    }

    [Fact]
    public void The_conda_variable_names_an_installation_only_through_its_scripts_folder()
    {
        var root = MakeConda();
        var elsewhere = Folder(_root, "elsewhere");
        Folder(elsewhere, "pkgs");

        Assert.Equal(root, CleanupCatalog.CondaRoot(Path.Combine(_root, "nobody"), Path.Combine(root, "Scripts", "conda.exe")), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(root, CleanupCatalog.CondaRoot(_profile, null), StringComparer.OrdinalIgnoreCase);
        // a folder that has a pkgs folder but is no installation, and a value that is not the scripts exe, give nothing
        Assert.Null(CleanupCatalog.CondaRoot(Path.Combine(_root, "nobody"), Path.Combine(elsewhere, "Scripts", "conda.exe")));
        Assert.Null(CleanupCatalog.CondaRoot(Path.Combine(_root, "nobody"), Path.Combine(root, "conda.exe")));
        Assert.Null(CleanupCatalog.CondaRoot(Path.Combine(_root, "nobody"), @"Scripts\conda.exe"));
        Assert.Null(CleanupCatalog.CondaRoot(Path.Combine(_root, "nobody"), "\0"));
    }

    // ---- conda cleans its own cache, unelevated only ----

    [Fact]
    public async Task Conda_runs_through_its_clean_command_unelevated()
    {
        var conda = MakeConda();
        var packages = Path.Combine(conda, "pkgs");
        var tarball = AgedFile(packages, "numpy.conda", TimeSpan.FromDays(3), 700);
        var jar = AgedFile(Path.Combine(_profile, ".m2", "repository"), "lib.jar", TimeSpan.FromDays(3), 300);
        var tool = new FakeTool
        {
            Behaviour = (_, _) =>
            {
                foreach (var file in Directory.GetFiles(packages))
                    File.Delete(file);
                return new ProcessResult(0, "", "");
            },
        };

        var outcome = await ServiceWith(tool, @"C:\tools\conda.exe").CleanAsync(ExtraRow(), progress: null, CancellationToken.None);

        var call = Assert.Single(tool.Calls);
        Assert.Equal(Path.Combine(conda, "Scripts", "conda.exe"), call.Exe);
        Assert.Equal(["clean", "--all", "--yes"], call.Args);
        Assert.Equal(packages, Assert.Single(tool.Environments)!["CONDA_PKGS_DIRS"]);
        Assert.False(File.Exists(tarball));
        Assert.False(File.Exists(jar));
        Assert.True(outcome.DeletedFiles >= 2);
        Assert.Equal(
            Path.Combine(conda, "Scripts", "conda.exe"),
            ExtraRow().CleanCommands[packages].FallbackPath);
    }

    [Fact]
    public async Task Conda_never_comes_from_the_path_and_is_not_started_without_its_own_executable()
    {
        var conda = MakeConda();
        var packages = Path.Combine(conda, "pkgs");
        var tarball = AgedFile(packages, "numpy.conda", TimeSpan.FromDays(3), 700);
        File.Delete(Path.Combine(conda, "Scripts", "conda.exe"));
        var tool = new FakeTool();

        // A conda.exe on the PATH is there for the lookup, but the row must not use it.
        await ServiceWith(tool, @"C:\tools\conda.exe").CleanAsync(ExtraRow(), progress: null, CancellationToken.None);

        Assert.Empty(tool.Calls);
        Assert.True(File.Exists(tarball));
    }

    [Fact]
    public async Task Conda_is_not_started_by_an_elevated_run_or_over_a_fresh_file()
    {
        var conda = MakeConda();
        var packages = Path.Combine(conda, "pkgs");
        var fresh = AgedFile(packages, "new.conda", TimeSpan.FromMinutes(5), 700);
        var tool = new FakeTool();
        var service = ServiceWith(tool, @"C:\tools\conda.exe");

        await service.CleanAsync(ExtraRow(), progress: null, CancellationToken.None);
        Assert.Empty(tool.Calls);
        Assert.True(File.Exists(fresh));

        File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow.AddDays(-3));
        File.SetCreationTimeUtc(fresh, DateTime.UtcNow.AddDays(-3));
        await service.CleanAsync(ExtraRow() with { NeedsElevation = true }, progress: null, CancellationToken.None);
        Assert.Empty(tool.Calls);

        ElevationService.IsElevatedForTest.Value = true;
        await service.CleanAsync(ExtraRow(), progress: null, CancellationToken.None);
        Assert.Empty(tool.Calls);
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void The_conda_command_is_denied_by_no_rule_of_the_command_deny_list()
    {
        var command = ExtraRowWithConda().CleanCommands.Values.Single();

        Assert.False(CommandDenyList.IsDenied("conda.exe", command.Arguments, out _));
        Assert.False(CommandDenyList.IsDenied("docker.exe", CleanupService.DockerPruneArguments, out _));
        Assert.False(CommandDenyList.IsDenied("docker.exe", ["--context", "default", "system", "df", "--format", "{{json .}}"], out _));
    }

    private CleanupTarget ExtraRowWithConda()
    {
        MakeConda();
        return ExtraRow();
    }

    // ---- the longer age of Gradle's distributions ----

    [Fact]
    public async Task Gradle_distributions_go_after_thirty_days_while_the_other_folders_use_the_row_age()
    {
        var oldDist = AgedFile(Path.Combine(_profile, ".gradle", "wrapper", "dists", "gradle-7"), "gradle.jar", TimeSpan.FromDays(40), 400);
        var newDist = AgedFile(Path.Combine(_profile, ".gradle", "wrapper", "dists", "gradle-8"), "gradle.jar", TimeSpan.FromDays(10), 400);
        var module = AgedFile(Path.Combine(_profile, ".gradle", "caches", "modules-2"), "a.jar", TimeSpan.FromHours(2), 400);
        var freshModule = AgedFile(Path.Combine(_profile, ".gradle", "caches", "modules-2"), "b.jar", TimeSpan.FromMinutes(5), 400);
        var service = ServiceWith(new FakeTool(), null);
        var row = ExtraRow();

        var scan = await service.ScanAsync(row, CancellationToken.None);
        Assert.Equal(2, scan.Files);

        await service.CleanAsync(row, progress: null, CancellationToken.None);

        Assert.False(File.Exists(oldDist));
        Assert.True(File.Exists(newDist));
        Assert.False(File.Exists(module));
        Assert.True(File.Exists(freshModule));
    }

    [Fact]
    public void A_folder_age_never_shortens_the_row_age()
    {
        var row = new CleanupTarget("t", "x", "y", CleanupKind.Directories, true, CleanupRiskLevel.Safe, "x")
        {
            MinFileAge = TimeSpan.FromDays(10),
            DirectoryMinFileAge = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\a"] = TimeSpan.FromDays(1),
                [@"C:\b"] = TimeSpan.FromDays(30),
            },
        };
        var now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal(now - TimeSpan.FromDays(10), CleanupService.AgeCutoffUtc(row, @"C:\a", now));
        Assert.Equal(now - TimeSpan.FromDays(30), CleanupService.AgeCutoffUtc(row, @"c:\B", now));
        Assert.Equal(now - TimeSpan.FromDays(10), CleanupService.AgeCutoffUtc(row, @"C:\other", now));
        Assert.Null(CleanupService.AgeCutoffUtc(row with { MinFileAge = null }, @"C:\other", now));
    }

    // ---- Docker: the build cache only ----

    private static string DockerDf(string reclaimable) =>
        "{\"Type\":\"Images\",\"TotalCount\":\"3\",\"Active\":\"1\",\"Size\":\"4GB\",\"Reclaimable\":\"3GB (75%)\"}\n"
        + "{\"Type\":\"Containers\",\"TotalCount\":\"2\",\"Active\":\"0\",\"Size\":\"10MB\",\"Reclaimable\":\"10MB (100%)\"}\n"
        + "{\"Type\":\"Local Volumes\",\"TotalCount\":\"1\",\"Active\":\"0\",\"Size\":\"1GB\",\"Reclaimable\":\"1GB (100%)\"}\n"
        + "{\"Type\":\"Build Cache\",\"TotalCount\":\"10\",\"Active\":\"0\",\"Size\":\"2GB\",\"Reclaimable\":\"" + reclaimable + " (100%)\"}\n";

    private static CleanupTarget DockerRow(string profile) =>
        CleanupCatalog.DeveloperTargets(profile, null, dockerInstalled: true).Single(t => t.Kind == CleanupKind.DockerBuildCache);

    [Fact]
    public async Task Docker_uses_builder_prune_only()
    {
        var cache = "2GB";
        var tool = new FakeTool
        {
            Behaviour = (_, args) =>
            {
                if (args is [_, _, "system", "df", ..])
                    return new ProcessResult(0, DockerDf(cache), "");

                cache = "0B";
                return new ProcessResult(0, "Total reclaimed space: 2GB", "");
            },
        };
        var service = ServiceWith(tool, @"C:\tools\docker.exe");

        var scan = await service.ScanAsync(DockerRow(_profile), CancellationToken.None);
        Assert.Equal(2_000_000_000, scan.Bytes);
        var entry = Assert.Single(scan.Entries!);
        Assert.Equal(CleanupService.DockerEntryPath, entry.Path);

        var outcome = await service.CleanAsync(DockerRow(_profile), progress: null, CancellationToken.None);

        Assert.Equal(2_000_000_000, outcome.FreedBytes);
        var prunes = tool.Calls.Where(c => c.Args[2] != "system").ToList();
        var prune = Assert.Single(prunes);
        Assert.Equal(["--context", "default", "builder", "prune", "--force", "--all"], prune.Args);
        Assert.Equal(@"C:\tools\docker.exe", prune.Exe);
        Assert.All(tool.Calls, call =>
        {
            Assert.DoesNotContain(call.Args, a => a is "image" or "container" or "volume" or "-a" or "--volumes");
            // --all belongs to the build cache prune alone (the measure never carries it).
            Assert.Equal(call.Args[2] == "builder", call.Args.Contains("--all"));
            Assert.False(call.Args is [_, _, "system", "prune", ..]);
            Assert.False(call.Args is [_, _, "system", not "df", ..]);
        });
    }

    [Fact]
    public async Task Docker_is_always_asked_on_the_default_context_with_the_host_variable_emptied()
    {
        var cache = "2GB";
        var tool = new FakeTool
        {
            Behaviour = (_, args) =>
            {
                if (args is [_, _, "system", "df", ..])
                    return new ProcessResult(0, DockerDf(cache), "");

                cache = "0B";
                return new ProcessResult(0, "", "");
            },
        };
        var service = ServiceWith(tool, @"C:\tools\docker.exe");

        await service.ScanAsync(DockerRow(_profile), CancellationToken.None);
        await service.CleanAsync(DockerRow(_profile), progress: null, CancellationToken.None);

        Assert.True(tool.Calls.Count >= 3);
        Assert.All(tool.Calls, call => Assert.Equal(["--context", "default"], call.Args[..2]));
        Assert.All(tool.Environments, environment => Assert.Equal(string.Empty, environment!["DOCKER_HOST"]));
    }

    [Fact]
    public async Task A_docker_that_is_not_running_is_reported_as_not_available_and_nothing_is_pruned()
    {
        var tool = new FakeTool
        {
            Behaviour = (_, _) => new ProcessResult(1, "", "error during connect: the docker daemon is not running"),
        };
        var service = ServiceWith(tool, @"C:\tools\docker.exe");

        var scan = await service.ScanAsync(DockerRow(_profile), CancellationToken.None);
        var outcome = await service.CleanAsync(DockerRow(_profile), progress: null, CancellationToken.None);

        Assert.Equal(0, scan.Bytes);
        Assert.Equal(LocalizationService.Instance["CleanupDockerNotRunning"], Assert.Single(scan.Entries!).DisplayName);
        Assert.Equal("CleanupDockerNotRunning", outcome.SkipKey);
        Assert.Equal(0, outcome.FreedBytes);
        Assert.All(tool.Calls, call => Assert.Equal("system", call.Args[2]));
    }

    [Fact]
    public async Task A_missing_docker_tool_runs_nothing()
    {
        var tool = new FakeTool();
        var service = ServiceWith(tool, null);

        var scan = await service.ScanAsync(DockerRow(_profile), CancellationToken.None);
        var outcome = await service.CleanAsync(DockerRow(_profile), progress: null, CancellationToken.None);

        Assert.Equal(0, scan.Bytes);
        Assert.Equal("CleanupDockerNotRunning", outcome.SkipKey);
        Assert.Empty(tool.Calls);
    }

    [Fact]
    public async Task Docker_is_not_pruned_when_the_entry_is_unticked_or_the_run_is_elevated()
    {
        var tool = new FakeTool { Behaviour = (_, _) => new ProcessResult(0, DockerDf("1GB"), "") };
        var service = ServiceWith(tool, @"C:\tools\docker.exe");

        await service.CleanAsync(DockerRow(_profile), null, CancellationToken.None, excludedEntryPaths: [CleanupService.DockerEntryPath]);
        Assert.Empty(tool.Calls);

        ElevationService.IsElevatedForTest.Value = true;
        var outcome = await service.CleanAsync(DockerRow(_profile), progress: null, CancellationToken.None);
        Assert.Empty(tool.Calls);
        Assert.True(outcome.Failed);
    }

    [Fact]
    public async Task An_elevated_scan_never_runs_the_docker_tool_and_reads_not_available()
    {
        var tool = new FakeTool { Behaviour = (_, _) => new ProcessResult(0, DockerDf("1GB"), "") };
        var service = ServiceWith(tool, @"C:\tools\docker.exe");

        ElevationService.IsElevatedForTest.Value = true;
        var scan = await service.ScanAsync(DockerRow(_profile), CancellationToken.None);

        Assert.Empty(tool.Calls);
        Assert.Equal(0, scan.Bytes);
        Assert.Equal(LocalizationService.Instance["CleanupDockerNotRunning"], Assert.Single(scan.Entries!).DisplayName);
    }

    [Fact]
    public async Task A_failing_prune_is_reported_as_failed_and_frees_nothing()
    {
        var tool = new FakeTool
        {
            Behaviour = (_, args) => args[2] == "system"
                ? new ProcessResult(0, DockerDf("1GB"), "")
                : new ProcessResult(3, "", "boom"),
        };

        var outcome = await ServiceWith(tool, @"C:\tools\docker.exe")
            .CleanAsync(DockerRow(_profile), progress: null, CancellationToken.None);

        Assert.True(outcome.Failed);
        Assert.Equal(3, outcome.ExitCode);
        Assert.Equal(0, outcome.FreedBytes);
    }

    [Fact]
    public async Task A_prune_that_leaves_the_cache_alone_is_not_credited()
    {
        var tool = new FakeTool { Behaviour = (_, _) => new ProcessResult(0, DockerDf("1GB"), "") };

        var outcome = await ServiceWith(tool, @"C:\tools\docker.exe")
            .CleanAsync(DockerRow(_profile), progress: null, CancellationToken.None);

        Assert.Equal(0, outcome.FreedBytes);
    }

    [Fact]
    public void The_prune_asks_for_every_unused_build_record_to_match_the_measured_figure()
    {
        // docker system df counts non-dangling unused records as reclaimable; only --all removes them.
        Assert.Contains("--all", CleanupService.DockerPruneArguments);
        Assert.Equal("builder", CleanupService.DockerPruneArguments[2]);
        Assert.Equal("prune", CleanupService.DockerPruneArguments[3]);
        Assert.DoesNotContain(CleanupService.DockerPruneArguments, a => a is "system" or "--volumes" or "image");
    }

    [Theory]
    [InlineData("0B", 0L)]
    [InlineData("12.5kB", 12_500L)]
    [InlineData("1.2GB (100%)", 1_200_000_000L)]
    [InlineData("3MiB", 3_145_728L)]
    [InlineData("2 GB", 2_000_000_000L)]
    public void Docker_sizes_are_read_in_decimal_and_binary_units(string text, long expected) =>
        Assert.Equal(expected, CleanupService.ParseDockerSize(text));

    [Theory]
    [InlineData("")]
    [InlineData("n/a")]
    [InlineData("GB")]
    public void An_unreadable_docker_size_gives_nothing(string text) =>
        Assert.Null(CleanupService.ParseDockerSize(text));

    [Fact]
    public void Only_the_build_cache_line_is_read_and_noise_is_ignored()
    {
        Assert.Equal(2_000_000_000L, CleanupService.ParseDockerBuildCacheBytes("WARNING: something\n" + DockerDf("2GB")));
        Assert.Equal(0L, CleanupService.ParseDockerBuildCacheBytes("{\"Type\":\"Images\",\"Reclaimable\":\"3GB (75%)\"}\n"));
        Assert.Null(CleanupService.ParseDockerBuildCacheBytes("Cannot connect to the Docker daemon\n"));
        Assert.Null(CleanupService.ParseDockerBuildCacheBytes(string.Empty));
    }
}
