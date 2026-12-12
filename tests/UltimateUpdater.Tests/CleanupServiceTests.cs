using System.Text;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// Directory removal after cleanup is bottom-up and non-recursive, each subdirectory delete only
/// succeeds when the folder is truly empty, so content the file pass did not remove makes the
/// directory removal fail closed instead of disappearing along with it.
/// </summary>
public class CleanupServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wu-cleanup-test-" + Guid.NewGuid());
    private readonly LoggingService _logging = new();

    private CleanupTarget Target(string directory) => new(
        "test-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true,
        RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
    {
        Directories = [directory],
    };

    /// <summary>
    /// Mirrors the real "thumbnail-cache" catalogue entry: the TOP target directory is literally named
    /// "Explorer", so <see cref="CleanupSafety.IsDeletableFile"/> only lets thumbcache*/iconcache* files
    /// through, everything else sharing that folder (Explorer's own settings) is left alone, even nested
    /// a level deeper. A subdirectory holding one of those refused files must survive the bottom-up pass.
    /// </summary>
    [Fact]
    public async Task A_subdirectory_holding_a_file_the_per_file_pass_refused_is_never_removed()
    {
        var explorerDir = Path.Combine(_root, "Explorer");
        var nested = Path.Combine(explorerDir, "nested");
        Directory.CreateDirectory(nested);
        var protectedFile = Path.Combine(nested, "Something else.dat");
        File.WriteAllText(protectedFile, "not a cache file");

        var service = new CleanupService(_logging);
        await service.CleanAsync(Target(explorerDir), progress: null, CancellationToken.None);

        Assert.True(Directory.Exists(nested), "a non-empty subdirectory must survive");
        Assert.True(File.Exists(protectedFile), "a file the per-file pass refused must survive");
    }

    [Fact]
    public async Task An_ordinary_empty_subdirectory_tree_is_fully_removed()
    {
        var nested = Path.Combine(_root, "a", "b", "c");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "leaf.tmp"), "gone soon");

        var service = new CleanupService(_logging);
        var outcome = await service.CleanAsync(Target(_root), progress: null, CancellationToken.None);

        Assert.Equal(1, outcome.DeletedFiles);
        Assert.False(Directory.Exists(Path.Combine(_root, "a")), "the whole now-empty tree should be gone");
    }

    /// <summary>
    /// The mechanism this relies on: a non-recursive <c>Directory.Delete</c> refuses to remove a
    /// directory that still holds ANYTHING, whatever the reason, a locked file included. The exact
    /// timing race (a file written into the target by something else, strictly between the file pass's
    /// snapshot and the subdirectory pass) is not independently reproducible in an automated test without
    /// a hook into that boundary; this proves the mechanism that closes it.
    /// </summary>
    [Fact]
    public async Task A_subdirectory_holding_a_locked_file_is_never_removed()
    {
        var subdir = Path.Combine(_root, "sub");
        Directory.CreateDirectory(subdir);
        var lockedFile = Path.Combine(subdir, "locked.tmp");
        using var handle = new FileStream(lockedFile, FileMode.Create, FileAccess.Write, FileShare.Read);

        var service = new CleanupService(_logging);
        await service.CleanAsync(Target(_root), progress: null, CancellationToken.None);

        Assert.True(Directory.Exists(subdir));
        Assert.True(File.Exists(lockedFile));
    }

    /// <summary>The dialog calls this figure files, so the folders that stay standing around a locked file
    /// must not be counted in it.</summary>
    [Fact]
    public async Task One_locked_file_five_levels_deep_counts_as_one_skipped_file()
    {
        var deep = Path.Combine(_root, "a", "b", "c", "d", "e");
        Directory.CreateDirectory(deep);
        var lockedFile = Path.Combine(deep, "locked.tmp");
        using var handle = new FileStream(lockedFile, FileMode.Create, FileAccess.Write, FileShare.Read);

        var service = new CleanupService(_logging);
        var outcome = await service.CleanAsync(Target(_root), progress: null, CancellationToken.None);

        Assert.Equal(1, outcome.SkippedFiles);
        Assert.True(File.Exists(lockedFile));
    }

    /// <summary>
    /// Progress for a target naming more than one directory ("user-temp" is both %TEMP% and
    /// LocalAppData\Temp) is computed across the whole target, never per directory, so it climbs
    /// monotonically start to finish. A bespoke synchronous IProgress&lt;T&gt; rather than
    /// System.Progress&lt;T&gt;: the latter marshals through a captured SynchronizationContext (or the
    /// thread pool when there is none), which gives no guarantee every report has actually run by the time
    /// CleanAsync's Task completes, this one records inline, on whichever thread reports it.
    /// </summary>
    [Fact]
    public async Task Progress_across_two_directories_never_drops_back_towards_zero()
    {
        var dirA = Path.Combine(_root, "a");
        var dirB = Path.Combine(_root, "b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        for (var i = 0; i < 30; i++)
            File.WriteAllText(Path.Combine(dirA, $"a{i}.tmp"), "x");
        for (var i = 0; i < 30; i++)
            File.WriteAllText(Path.Combine(dirB, $"b{i}.tmp"), "x");

        var target = new CleanupTarget("test-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [dirA, dirB],
        };

        var progress = new SyncProgress<CleanupProgress>();
        var service = new CleanupService(_logging) { ProgressInterval = TimeSpan.Zero };
        await service.CleanAsync(target, progress, CancellationToken.None);

        Assert.NotEmpty(progress.Reports);
        for (var i = 1; i < progress.Reports.Count; i++)
        {
            Assert.True(
                progress.Reports[i].Percent >= progress.Reports[i - 1].Percent,
                $"percent dropped from {progress.Reports[i - 1].Percent} to {progress.Reports[i].Percent} " +
                $"(report {i}), the old per-directory reset is back.");
        }
    }

    /// <summary>
    /// %TEMP%\chocolatey and %TEMP%\NuGetScratch belong to the package-manager cache but sit
    /// inside "user-temp". The catalogue hands the outer target the inner one's paths as exclusions, and the
    /// service leaves everything at or below them alone, otherwise deselecting the cache would protect
    /// nothing, and selecting both would count the same bytes twice.
    /// </summary>
    [Fact]
    public async Task A_directory_another_target_owns_is_neither_measured_nor_emptied()
    {
        var owned = Path.Combine(_root, "chocolatey");
        Directory.CreateDirectory(owned);
        var theirs = Path.Combine(owned, "theirs.tmp");
        File.WriteAllText(theirs, "belongs to the package-manager cache");
        File.WriteAllText(Path.Combine(_root, "mine.tmp"), "belongs to user-temp");

        var target = new CleanupTarget("outer", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [_root],
            ExcludedDirectories = [owned],
        };

        var service = new CleanupService(_logging);
        var scan = await service.ScanAsync(target, CancellationToken.None);
        var outcome = await service.CleanAsync(target, progress: null, CancellationToken.None);

        Assert.Equal(1, scan.Files);
        Assert.Equal(1, outcome.DeletedFiles);
        Assert.True(File.Exists(theirs), "the other target's file must survive");
        Assert.True(Directory.Exists(owned), "the other target's directory must survive");
    }

    /// <summary>The catalogue side of the same fix: the nested path is assigned to whoever named it exactly.</summary>
    [Fact]
    public void Nested_catalogue_paths_are_excluded_from_the_target_that_merely_contains_them()
    {
        var temp = Path.Combine(_root, "Temp");
        var inner = Path.Combine(temp, "chocolatey");

        var disjoint = CleanupCatalog.WithDisjointPaths(
        [
            new CleanupTarget("user-temp", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x") { Directories = [temp] },
            new CleanupTarget("package-manager-cache", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x") { Directories = [inner] },
        ]);

        Assert.Equal([inner], disjoint[0].ExcludedDirectories);
        Assert.Empty(disjoint[1].ExcludedDirectories);
    }

    // ---- Detail list: grouped by folder/program, never file by file ----

    [Fact]
    public async Task ScanAsync_groups_directory_target_files_into_one_entry_per_first_level_subfolder()
    {
        var appA = Path.Combine(_root, "VendorA");
        var appB = Path.Combine(_root, "VendorB");
        Directory.CreateDirectory(appA);
        Directory.CreateDirectory(appB);
        File.WriteAllText(Path.Combine(appA, "cache1.tmp"), "aa");
        File.WriteAllText(Path.Combine(appA, "cache2.tmp"), "aa");
        File.WriteAllText(Path.Combine(appB, "cache1.tmp"), "b");

        var target = new CleanupTarget("test-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [_root],
        };

        var service = new CleanupService(_logging);
        var result = await service.ScanAsync(target, CancellationToken.None);

        Assert.NotNull(result.Entries);
        var byPath = result.Entries!.ToDictionary(e => e.Path);
        Assert.Equal(2, byPath[appA].Files);
        Assert.Equal(TestSizes.AllocatedUnder(appA), byPath[appA].Bytes);
        Assert.Equal(1, byPath[appB].Files);
        Assert.Equal(TestSizes.AllocatedUnder(appB), byPath[appB].Bytes);
    }

    /// <summary>A file sitting directly in the configured root (no vendor subfolder at all, %TEMP% itself
    /// often has some) still needs a row of its own rather than vanishing from the detail list.</summary>
    [Fact]
    public async Task ScanAsync_groups_loose_files_directly_in_the_root_into_their_own_entry()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "loose.tmp"), "loose file, no subfolder");

        var target = new CleanupTarget("test-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [_root],
        };

        var service = new CleanupService(_logging);
        var result = await service.ScanAsync(target, CancellationToken.None);

        Assert.NotNull(result.Entries);
        var entry = Assert.Single(result.Entries!);
        Assert.Equal(_root, entry.Path);
        Assert.Equal(1, entry.Files);
    }

    /// <summary>Unchecking a detail-list row must clean everything else in the target while leaving exactly
    /// that row's own files untouched.</summary>
    [Fact]
    public async Task CleanAsync_leaves_an_excluded_entrys_files_untouched_while_cleaning_the_rest()
    {
        var appA = Path.Combine(_root, "VendorA");
        var appB = Path.Combine(_root, "VendorB");
        Directory.CreateDirectory(appA);
        Directory.CreateDirectory(appB);
        var fileA = Path.Combine(appA, "cache1.tmp");
        var fileB = Path.Combine(appB, "cache1.tmp");
        File.WriteAllText(fileA, "a");
        File.WriteAllText(fileB, "b");

        var target = new CleanupTarget("test-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [_root],
        };

        var service = new CleanupService(_logging);
        var outcome = await service.CleanAsync(
            target, progress: null, CancellationToken.None, excludedEntryPaths: [appA]);

        Assert.Equal(1, outcome.DeletedFiles);
        Assert.True(File.Exists(fileA), "the excluded entry's file must survive");
        Assert.False(File.Exists(fileB), "the non-excluded entry's file must be gone");
    }

    /// <summary>
    /// The same rule for an excluded row that holds no files at all, only folders: the
    /// empty-subdirectory pass must also honor the exclusion, not just the per-file pass.
    /// </summary>
    [Fact]
    public async Task CleanAsync_leaves_an_excluded_entrys_empty_subdirectories_standing()
    {
        var kept = Path.Combine(_root, "KeptVendor");
        var keptNested = Path.Combine(kept, "nested", "deeper");
        var cleaned = Path.Combine(_root, "CleanedVendor", "nested");
        Directory.CreateDirectory(keptNested);
        Directory.CreateDirectory(cleaned);

        var target = new CleanupTarget("test-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [_root],
        };

        var service = new CleanupService(_logging);
        await service.CleanAsync(target, progress: null, CancellationToken.None, excludedEntryPaths: [kept]);

        Assert.True(Directory.Exists(keptNested), "the excluded entry's deepest folder must survive");
        Assert.True(Directory.Exists(kept), "the excluded entry's own folder must survive");
        Assert.False(Directory.Exists(cleaned), "an empty folder outside the excluded entry is still removed");
    }

    /// <summary>The elevated pipe must never carry an unbounded list: anything past the cap folds into a
    /// count/byte total instead of one more row each.</summary>
    [Fact]
    public async Task ScanAsync_caps_the_detail_list_and_sums_the_rest_as_omitted()
    {
        const int subfolderCount = 505;
        for (var i = 0; i < subfolderCount; i++)
        {
            var dir = Path.Combine(_root, $"v{i:000}");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "f.tmp"), "x");
        }

        var target = new CleanupTarget("test-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true, RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [_root],
        };

        var service = new CleanupService(_logging);
        var result = await service.ScanAsync(target, CancellationToken.None);

        Assert.NotNull(result.Entries);
        Assert.Equal(500, result.Entries!.Count);
        Assert.Equal(subfolderCount - 500, result.OmittedEntryCount);
        Assert.Equal((subfolderCount - 500) * TestSizes.Allocated(Path.Combine(_root, "v000", "f.tmp")), result.OmittedEntryBytes); // every omitted entry holds one equal file
        Assert.Equal(subfolderCount, result.Files); // the true total is unaffected by the cap
    }

    // ---- Recycle-bin-instead-of-delete, and its elevated-target exception ----

    /// <summary>The option is honoured unelevated, and a target that needs elevation ignores it no matter
    /// what the user has switched on. Pure, no I/O, so this proves the POLICY without a test having to
    /// move a real file anywhere.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void ShouldUseRecycleBin_is_on_only_when_asked_and_the_target_does_not_need_elevation(
        bool recycleInsteadOfDelete, bool needsElevation, bool expected) =>
        Assert.Equal(expected, CleanupService.ShouldUseRecycleBin(recycleInsteadOfDelete, needsElevation));

    /// <summary>With the option on, a file target's contents land in the recycle bin, not gone for good,
    /// same "moved, not deleted, so nothing is lost even if the assertions are wrong" reasoning as
    /// RecycleBinDeleterTests' own live-run test.</summary>
    [Fact]
    public async Task CleanAsync_with_recycleInsteadOfDelete_moves_files_to_the_recycle_bin_not_a_permanent_delete()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "marker.txt");
        File.WriteAllText(file, "wu-punkt20-recycle-test");

        var service = new CleanupService(_logging);
        var outcome = await service.CleanAsync(
            Target(_root), progress: null, CancellationToken.None, recycleInsteadOfDelete: true);

        Assert.Equal(1, outcome.DeletedFiles);
        Assert.False(File.Exists(file), "the file must be gone from its original location");
    }

    // ---- Registry cleanup must work only what it is given, never scan on its own ----

    private static Models.Settings.RegistryCleanupSettings RegistrySettings() => new()
    {
        BackupFolder = TestTempRun.Create("wu-registry-backup-"),
        RetentionCount = 1,
    };

    private static CleanupTarget RegistryTarget() => new(
        "test-registry-target", "x", "y", CleanupKind.RegistryCleanup, DefaultEnabled: false,
        RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "x", NeedsElevation: true)
    {
        RegistryCategories = [RegistryCleanupCategory.UninstallEntries],
    };

    /// <summary>
    /// A target with nothing to clean must return instantly without ever touching the registry, even
    /// with a real broken uninstall entry present that a live scan of this exact category WOULD find,
    /// proving CleanAsync never falls back to scanning for itself.
    /// </summary>
    [Trait("Layer", "Integration")]
    [Fact]
    public async Task CleanAsync_with_no_registry_findings_touches_nothing_even_if_a_live_scan_would_find_something()
    {
        const string name = "wu-test-punkt9-untouched.exe";
        const string uninstallRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var keyPath = $@"HKCU\{uninstallRoot}\{name}";

        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{uninstallRoot}\{name}"))
            key!.SetValue("UninstallString", @"C:\this-path-does-not-exist-punkt9.exe");

        try
        {
            var service = new CleanupService(_logging);
            var outcome = await service.CleanAsync(
                RegistryTarget(),
                progress: null,
                cancellationToken: CancellationToken.None,
                registrySettings: RegistrySettings(),
                registryFindings: []);

            Assert.Equal(0, outcome.DeletedFiles);
            Assert.True(RegistryCleanupScanner.KeyExists(keyPath), "nothing was given to clean, so nothing may be touched");
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{uninstallRoot}\{name}", throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// CleanAsync cleans ONLY the findings it was given, never "everything broken in the category", a
    /// second, equally broken entry the caller did not pass in must survive.
    /// </summary>
    [Trait("Layer", "Integration")]
    [Fact]
    public async Task CleanAsync_cleans_only_the_given_registry_findings_not_every_broken_entry_in_the_category()
    {
        const string givenName = "wu-test-punkt9-given.exe";
        const string otherName = "wu-test-punkt9-other.exe";
        const string uninstallRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var givenKeyPath = $@"HKCU\{uninstallRoot}\{givenName}";
        var otherKeyPath = $@"HKCU\{uninstallRoot}\{otherName}";

        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{uninstallRoot}\{givenName}"))
            key!.SetValue("UninstallString", @"C:\this-path-does-not-exist-punkt9-a.exe");
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{uninstallRoot}\{otherName}"))
            key!.SetValue("UninstallString", @"C:\this-path-does-not-exist-punkt9-b.exe");

        try
        {
            var given = new RegistryFinding(
                RegistryCleanupCategory.UninstallEntries, givenKeyPath, null, givenName, @"C:\this-path-does-not-exist-punkt9-a.exe");

            var service = new CleanupService(_logging);
            var outcome = await service.CleanAsync(
                RegistryTarget(),
                progress: null,
                cancellationToken: CancellationToken.None,
                registrySettings: RegistrySettings(),
                registryFindings: [given]);

            Assert.Equal(1, outcome.DeletedFiles);
            Assert.False(RegistryCleanupScanner.KeyExists(givenKeyPath), "the given finding must be deleted");
            Assert.True(RegistryCleanupScanner.KeyExists(otherKeyPath), "an equally broken entry that was NOT given must survive");
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{uninstallRoot}\{givenName}", throwOnMissingSubKey: false);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{uninstallRoot}\{otherName}", throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// The elevated worker loops over every selected target and hands each one the SAME flat finding list,
    /// while the backup only ever covers the roots of the target being cleaned right now. Cleaning one
    /// target must therefore never touch a finding that belongs to another category, it would be gone before
    /// its own target had a chance to back it up, and which of the two lost is decided by catalogue order.
    /// </summary>
    [Trait("Layer", "Integration")]
    [Fact]
    public async Task CleanAsync_never_deletes_a_registry_finding_belonging_to_another_category()
    {
        // A finding of a category the target does not cover (here a number of a removed one).
        var removedCategory = (RegistryCleanupCategory)2;
        var ownName = "wu-test-scope-own-" + Guid.NewGuid().ToString("N")[..8] + ".exe";
        const string uninstallRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var ownKeyPath = $@"HKCU\{uninstallRoot}\{ownName}";

        var clsid = $"{{{Guid.NewGuid()}}}";
        var clsidSubPath = $@"SOFTWARE\Classes\CLSID\{clsid}";
        var clsidKeyPath = $@"HKCU\{clsidSubPath}";
        const string brokenServer = @"C:\this-dll-does-not-exist-scope.dll";

        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{uninstallRoot}\{ownName}"))
            key!.SetValue("UninstallString", @"C:\this-path-does-not-exist-scope.exe");
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{clsidSubPath}\InprocServer32"))
            key!.SetValue("UninstallString", brokenServer);

        try
        {
            var own = new RegistryFinding(
                RegistryCleanupCategory.UninstallEntries, ownKeyPath, null, ownName, @"C:\this-path-does-not-exist-scope.exe");
            var foreign = new RegistryFinding(
                removedCategory, clsidKeyPath, null, clsid, brokenServer);

            var service = new CleanupService(_logging);
            var outcome = await service.CleanAsync(
                RegistryTarget(),
                progress: null,
                cancellationToken: CancellationToken.None,
                registrySettings: RegistrySettings(),
                registryFindings: [own, foreign]);

            Assert.Equal(1, outcome.DeletedFiles);
            Assert.False(RegistryCleanupScanner.KeyExists(ownKeyPath), "this target's own finding must be deleted");

            Assert.True(
                RegistryCleanupScanner.KeyExists(clsidKeyPath),
                "a finding outside this target's roots must survive, its own target has not backed it up yet");
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{uninstallRoot}\{ownName}", throwOnMissingSubKey: false);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(clsidSubPath, throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// A real scan of the one catalogue row finds a planted broken uninstall entry (HKCU, writable without
    /// admin) end to end and carries the actual finding (not just a count) back, so the caller has
    /// something to hand to CleanAsync later; it is a whole-key finding.
    /// </summary>
    [Trait("Layer", "Integration")]
    [Fact]
    public async Task ScanAsync_on_the_uninstall_entries_target_reports_a_planted_broken_entry()
    {
        const string uninstallRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var name = "wu-test-scan-uninstall-" + Guid.NewGuid().ToString("N")[..8];

        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{uninstallRoot}\{name}"))
        {
            key!.SetValue("DisplayName", name);
            key.SetValue("UninstallString", @"C:\this-path-does-not-exist-scan-uninstall.exe");
        }

        try
        {
            var target = RegistryCleanupCatalog.Build().Single(t => t.Id == "registry-orphaned-uninstall");

            var service = new CleanupService(_logging);
            var result = await service.ScanAsync(target, CancellationToken.None);

            var finding = Assert.Single(result.RegistryFindings!, f => f.DisplayName == name);
            Assert.Equal(RegistryCleanupCategory.UninstallEntries, finding.Category);
            Assert.Null(finding.ValueName);
            Assert.Equal($@"HKCU\{uninstallRoot}\{name}", finding.KeyPath);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{uninstallRoot}\{name}", throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// Unticking a registry row, for this run, or permanently through the context menu, which also
    /// lowers the count the dialog shows, decides what is cleaned exactly as it does for a file row.
    /// </summary>
    [Trait("Layer", "Integration")]
    [Fact]
    public async Task CleanAsync_leaves_an_excluded_registry_finding_untouched()
    {
        var keptName = "wu-test-excluded-kept-" + Guid.NewGuid().ToString("N")[..8] + ".exe";
        var cleanedName = "wu-test-excluded-cleaned-" + Guid.NewGuid().ToString("N")[..8] + ".exe";
        const string uninstallRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var keptKeyPath = $@"HKCU\{uninstallRoot}\{keptName}";
        var cleanedKeyPath = $@"HKCU\{uninstallRoot}\{cleanedName}";

        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{uninstallRoot}\{keptName}"))
            key!.SetValue("UninstallString", @"C:\this-path-does-not-exist-excluded-a.exe");
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{uninstallRoot}\{cleanedName}"))
            key!.SetValue("UninstallString", @"C:\this-path-does-not-exist-excluded-b.exe");

        try
        {
            var kept = new RegistryFinding(
                RegistryCleanupCategory.UninstallEntries, keptKeyPath, null, keptName, @"C:\this-path-does-not-exist-excluded-a.exe");
            var cleaned = new RegistryFinding(
                RegistryCleanupCategory.UninstallEntries, cleanedKeyPath, null, cleanedName, @"C:\this-path-does-not-exist-excluded-b.exe");

            var service = new CleanupService(_logging);
            var outcome = await service.CleanAsync(
                RegistryTarget(),
                progress: null,
                cancellationToken: CancellationToken.None,
                registrySettings: RegistrySettings(),
                registryFindings: [kept, cleaned],
                // the detail list keys a registry row by its key path, and matches case-insensitively
                excludedEntryPaths: [keptKeyPath.ToUpperInvariant()]);

            Assert.True(RegistryCleanupScanner.KeyExists(keptKeyPath), "the excluded finding must survive");
            Assert.Equal(1, outcome.DeletedFiles);
            Assert.False(RegistryCleanupScanner.KeyExists(cleanedKeyPath), "the rest of the target must still be cleaned");
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{uninstallRoot}\{keptName}", throwOnMissingSubKey: false);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"{uninstallRoot}\{cleanedName}", throwOnMissingSubKey: false);
        }
    }

    // ---- Recycle bin: one row per drive ----

    [Theory]
    [InlineData("D:\\", null, "D:\\")]
    [InlineData("D:\\", "", "D:\\")]
    [InlineData("D:\\", "  ", "D:\\")]
    [InlineData("D:\\", "Data", "D:\\ (Data)")]
    public void DriveEntryDisplayName_falls_back_to_the_bare_letter_without_a_real_label(string drive, string? label, string expected)
    {
        Assert.Equal(expected, CleanupService.DriveEntryDisplayName(drive, label));
    }

    private static CleanupEntry RecycledFile(string contentPath, string originalPath, long bytes) => new(
        contentPath, Path.GetFileName(originalPath), bytes, 1,
        DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, CleanupEntryType.Other, originalPath);

    /// <summary>
    /// The decision the shell's whole-bin call hangs on. Only a drive whose every listed row is still
    /// ticked AND which had nothing left off the list may take it, it removes items past the per-drive
    /// budget too, which the user never saw. Everything else deletes exactly the ticked rows.
    /// </summary>
    [Fact]
    public void PlanRecycleBinEmpty_takes_the_shell_path_only_for_a_fully_selected_complete_drive()
    {
        CleanupEntry[] entries =
        [
            RecycledFile(@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt", @"C:\Users\x\a.txt", 100),
            RecycledFile(@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RBBB.txt", @"C:\Users\x\b.txt", 200),
            RecycledFile(@"D:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RCCC.txt", @"D:\data\c.txt", 300),
        ];

        RecycleBinDriveSummary[] drives =
        [
            new(@"C:\", @"C:\", 2, 2, 300, 300, DetailsAvailable: true),
            new(@"D:\", @"D:\ (Data)", 1, 1, 300, 300, DetailsAvailable: true),
        ];

        // Nothing unticked, nothing left out: both drives go the fast way, and carry no row list with them.
        var all = CleanupService.PlanRecycleBinEmpty(entries, drives, null);
        Assert.Equal(2, all.Count);
        Assert.All(all, plan => Assert.True(plan.UseShellEmpty));
        Assert.All(all, plan => Assert.Empty(plan.Entries));

        // One row unticked on C:, that drive falls to the per-row path with exactly the rest, D: is untouched.
        var partial = CleanupService.PlanRecycleBinEmpty(
            entries, drives, [@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt"]);
        var cDrive = Assert.Single(partial, plan => plan.Root == @"C:\");
        Assert.False(cDrive.UseShellEmpty);
        Assert.Equal([@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RBBB.txt"], cDrive.Entries.Select(e => e.Path));
        Assert.True(Assert.Single(partial, plan => plan.Root == @"D:\").UseShellEmpty);
    }

    /// <summary>Only what the user confirmed in the dialog may go. An item recycled after the dialog's scan was
    /// never shown, so neither the per-row path nor the shell's whole-bin call may take it.</summary>
    [Fact]
    public void PlanRecycleBinEmpty_deletes_only_the_confirmed_items_when_the_bin_gained_one_since_the_scan()
    {
        const string a = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt";
        const string b = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RBBB.txt";
        const string c = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RCCC.txt";
        CleanupEntry[] fresh =
        [
            RecycledFile(a, @"C:\Users\x\a.txt", 100),
            RecycledFile(b, @"C:\Users\x\b.txt", 100),
            RecycledFile(c, @"C:\Users\x\c.txt", 100),
        ];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 3, 3, 300, 300, DetailsAvailable: true)];

        var plan = Assert.Single(CleanupService.PlanRecycleBinEmpty(fresh, drives, null, confirmedEntryPaths: [a, b]));

        Assert.False(plan.UseShellEmpty);
        Assert.Equal([a, b], plan.Entries.Select(e => e.Path).Order());
    }

    /// <summary>The fast path stays available when nothing was added since the scan.</summary>
    [Fact]
    public void PlanRecycleBinEmpty_still_takes_the_shell_path_when_the_bin_matches_what_was_confirmed()
    {
        const string a = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt";
        const string b = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RBBB.txt";
        CleanupEntry[] fresh = [RecycledFile(a, @"C:\Users\x\a.txt", 100), RecycledFile(b, @"C:\Users\x\b.txt", 100)];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 2, 2, 200, 200, DetailsAvailable: true)];

        var plan = Assert.Single(CleanupService.PlanRecycleBinEmpty(fresh, drives, null, confirmedEntryPaths: [a, b]));

        Assert.True(plan.UseShellEmpty);
    }

    /// <summary>The whole-bin call also destroys an item recycled between the plan and the call, so it needs a
    /// fresh count equal to the planned one; a plan of 3 over a bin that now holds 4 (or one that cannot be
    /// counted) falls back to the three planned rows.</summary>
    [Fact]
    public void The_whole_bin_call_needs_the_fresh_count_to_equal_the_planned_one()
    {
        const string a = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt";
        const string b = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RBBB.txt";
        const string c = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RCCC.txt";
        CleanupEntry[] fresh =
        [
            RecycledFile(a, @"C:\Users\x\a.txt", 100),
            RecycledFile(b, @"C:\Users\x\b.txt", 100),
            RecycledFile(c, @"C:\Users\x\c.txt", 100),
        ];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 3, 3, 300, 300, DetailsAvailable: true)];

        var plan = Assert.Single(CleanupService.PlanRecycleBinEmpty(fresh, drives, null));

        Assert.True(plan.UseShellEmpty);
        Assert.Equal(3, plan.FoundCount);
        Assert.Equal([a, b, c], plan.FallbackEntries!.Select(e => e.Path).Order());
        Assert.True(CleanupService.ShellEmptyStillMatchesPlan(plan, queried: true, itemsNow: 3, bytesNow: 300));
        Assert.False(CleanupService.ShellEmptyStillMatchesPlan(plan, queried: true, itemsNow: 4, bytesNow: 400));
        Assert.False(CleanupService.ShellEmptyStillMatchesPlan(plan, queried: false, itemsNow: 0, bytesNow: 0));
        Assert.Equal(300, plan.FoundBytes);
    }

    /// <summary>One item restored and another recycled in its place keeps the count: only the byte total
    /// shows the swap, and the whole-bin call must not be taken then.</summary>
    [Fact]
    public void The_whole_bin_call_is_refused_when_the_count_holds_but_the_byte_total_changed()
    {
        const string a = @"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt";
        CleanupEntry[] fresh = [RecycledFile(a, @"C:\Users\x\a.txt", 100)];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 1, 1, 100, 100, DetailsAvailable: true)];

        var plan = Assert.Single(CleanupService.PlanRecycleBinEmpty(fresh, drives, null));

        Assert.True(CleanupService.ShellEmptyStillMatchesPlan(plan, queried: true, itemsNow: 1, bytesNow: 100));
        Assert.False(CleanupService.ShellEmptyStillMatchesPlan(plan, queried: true, itemsNow: 1, bytesNow: 250));
    }

    /// <summary>Nothing confirmed means nothing deleted, however much the bin holds now.</summary>
    [Fact]
    public void PlanRecycleBinEmpty_deletes_nothing_when_nothing_was_confirmed()
    {
        CleanupEntry[] fresh = [RecycledFile(@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt", @"C:\Users\x\a.txt", 100)];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 1, 1, 100, 100, DetailsAvailable: true)];

        Assert.Empty(CleanupService.PlanRecycleBinEmpty(fresh, drives, null, confirmedEntryPaths: []));
    }

    /// <summary>A drive whose bin holds more than the list shows can never take the fast path, even with
    /// every shown row still ticked: the rows past the budget were never on screen.</summary>
    [Fact]
    public void PlanRecycleBinEmpty_never_takes_the_shell_path_when_rows_were_left_out()
    {
        CleanupEntry[] entries = [RecycledFile(@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt", @"C:\Users\x\a.txt", 100)];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 9, 1, 900, 100, DetailsAvailable: true)];

        var plan = Assert.Single(CleanupService.PlanRecycleBinEmpty(entries, drives, null));
        Assert.False(plan.UseShellEmpty);
        Assert.Single(plan.Entries);
    }

    /// <summary>The age filter hides younger files from the list, but they are still in the bin: a drive
    /// whose every listed row is ticked must still go row by row, or the shell's whole-bin call deletes the
    /// very files the filter promised to keep.</summary>
    [Fact]
    public void PlanRecycleBinEmpty_never_takes_the_shell_path_when_the_age_filter_hid_files()
    {
        CleanupEntry[] entries = [RecycledFile(@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt", @"C:\Users\x\a.txt", 100)];
        RecycleBinDriveSummary[] drives =
            [new(@"C:\", @"C:\", 1, 1, 100, 100, DetailsAvailable: true, AgeFilterHidItems: true)];

        var plan = Assert.Single(CleanupService.PlanRecycleBinEmpty(entries, drives, null));
        Assert.False(plan.UseShellEmpty);
        Assert.Equal([@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt"], plan.Entries.Select(e => e.Path));
    }

    /// <summary>An aggregate row carries no per-item date, so under an active age filter neither the shell
    /// call nor a per-row delete can honour it: the drive is left alone.</summary>
    [Fact]
    public void PlanRecycleBinEmpty_leaves_a_listing_less_drive_alone_under_an_age_filter()
    {
        CleanupEntry[] entries =
        [
            new(@"C:\", @"C:\", 900, 9, DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.Other),
        ];
        RecycleBinDriveSummary[] drives =
            [new(@"C:\", @"C:\", 1, 1, 900, 900, DetailsAvailable: false, AgeFilterHidItems: true)];

        Assert.Empty(CleanupService.PlanRecycleBinEmpty(entries, drives, null));
    }

    /// <summary>A drive the user unticked entirely is not in the plan at all, it is kept, not skipped,
    /// and must never show up in the run's "could not remove" figure.</summary>
    [Fact]
    public void PlanRecycleBinEmpty_leaves_out_a_drive_with_nothing_selected()
    {
        CleanupEntry[] entries = [RecycledFile(@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RAAA.txt", @"C:\Users\x\a.txt", 100)];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 1, 1, 100, 100, DetailsAvailable: true)];

        Assert.Empty(CleanupService.PlanRecycleBinEmpty(
            entries, drives, [@"c:\$recycle.bin\s-1-5-21-1-2-3-1001\$raaa.txt"])); // case-insensitive, as Windows paths are
    }

    /// <summary>
    /// The clean-time re-scan can fail to enumerate a bin the dialog's own scan listed file by file (an
    /// unreadable bin folder, or no own SID this pass). That drive then arrives as a single aggregate row
    /// for the whole bin, which the user's per-file unticks cannot match, so every check for "is anything
    /// still excluded here" comes up empty and the drive looks completely selected. Taking the shell's
    /// whole-bin call on the strength of that would permanently delete exactly the files the user kept.
    /// </summary>
    [Fact]
    public void PlanRecycleBinEmpty_never_empties_a_listing_less_drive_the_user_excluded_something_on()
    {
        CleanupEntry[] entries =
        [
            new(@"C:\", @"C:\", 900, 9, DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.Other),
        ];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 1, 1, 900, 900, DetailsAvailable: false)];

        // The path the user unticked while the list still had one, it names a file, the row names the drive.
        var plans = CleanupService.PlanRecycleBinEmpty(
            entries, drives, [@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RKEEP.txt"]);

        Assert.Empty(plans);
    }

    /// <summary>A bin that cannot be listed is never emptied through the shell's whole-bin call, even with
    /// nothing excluded: that call would also take files recycled after the confirm. The aggregate row falls
    /// to the per-row path, which refuses it, so the drive counts as skipped and stays as it is.</summary>
    [Fact]
    public void PlanRecycleBinEmpty_never_uses_the_whole_bin_call_for_a_listing_less_drive()
    {
        CleanupEntry[] entries =
        [
            new(@"C:\", @"C:\", 900, 9, DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.Other),
        ];
        RecycleBinDriveSummary[] drives = [new(@"C:\", @"C:\", 1, 1, 900, 900, DetailsAvailable: false)];

        Assert.False(Assert.Single(CleanupService.PlanRecycleBinEmpty(entries, drives, null)).UseShellEmpty);
        Assert.False(Assert.Single(CleanupService.PlanRecycleBinEmpty(
            entries, drives, null, [@"C:\"])).UseShellEmpty);

        // An exclusion on a DIFFERENT drive says nothing about this one: still no whole-bin call.
        Assert.False(Assert.Single(CleanupService.PlanRecycleBinEmpty(
            entries, drives, [@"D:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RKEEP.txt"])).UseShellEmpty);
    }

    [Fact]
    public void DeleteRecycledItem_refuses_the_aggregate_row_of_a_listing_less_drive()
    {
        var aggregate = new CleanupEntry(
            @"C:\", @"C:\", 900, 9, DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.Other);

        Assert.False(new CleanupService(_logging).DeleteRecycledItem(aggregate, "S-1-5-21-1-2-3-1001"));
    }

    /// <summary>The row budget: an equal share per drive with content, never under the floor, and what a
    /// small drive does not need goes to the drives that do.</summary>
    [Fact]
    public void SplitEntryBudget_shares_the_cap_and_hands_on_what_a_drive_does_not_need()
    {
        var even = CleanupService.SplitEntryBudget(new Dictionary<string, int> { [@"C:\"] = 400, [@"D:\"] = 400 });
        Assert.Equal(250, even[@"C:\"]);
        Assert.Equal(250, even[@"D:\"]);

        // D: needs 10 of its 250, so C: may keep going past its own share up to what it actually has.
        var lopsided = CleanupService.SplitEntryBudget(new Dictionary<string, int> { [@"C:\"] = 900, [@"D:\"] = 10 });
        Assert.Equal(490, lopsided[@"C:\"]);
        Assert.Equal(10, lopsided[@"D:\"]);

        // A drive never drops below the floor, however many drives there are.
        var many = CleanupService.SplitEntryBudget(
            Enumerable.Range(0, 20).ToDictionary(i => $@"{(char)('C' + i)}:\", _ => 999));
        Assert.All(many.Values, budget => Assert.Equal(50, budget));

        Assert.Empty(CleanupService.SplitEntryBudget(new Dictionary<string, int> { [@"C:\"] = 0 }));
    }

    /// <summary>
    /// Real smoke test against this machine's actual recycle bin (same "runs for real, asserts only
    /// structural invariants" spirit as <c>RecycleBinDeleterTests.cs</c>), the per-drive enumeration and
    /// the <c>SHQueryRecycleBin</c> fallback have no other test that actually executes them. Never asserts
    /// on WHAT is in the bin (unknown, machine-dependent), only that the shape holds: a non-negative total,
    /// a summary per drive that has rows, and every detail row naming a real original path.
    /// </summary>
    [Fact]
    public async Task ScanAsync_for_the_recycle_bin_lists_real_files_without_throwing()
    {
        var target = new CleanupTarget(
            "recycle-bin", "x", "y", CleanupKind.RecycleBin, DefaultEnabled: false,
            RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "x");

        // The one live run: a real drive for this scan only, the empty default back right after it. The drive with
        // the fewest items in its bin, so the run proves the real format without reading a bin of tens of
        // thousands of items, which took minutes on a busy machine and stalled the suite.
        CleanupScanResult result;
        CleanupService.RecycleBinDriveRootsOverride = [SmallestRealBinDrive()];
        try
        {
            result = await new CleanupService(_logging).ScanAsync(target, CancellationToken.None);
        }
        finally
        {
            CleanupService.RecycleBinDriveRootsOverride = RecycleBinIsolation.NoDrives;
        }

        Assert.True(result.Bytes >= 0);
        Assert.True(result.Files >= 0);
        var roots = DriveInfo.GetDrives().Select(d => d.RootDirectory.FullName).ToList();

        foreach (var entry in result.Entries ?? [])
        {
            Assert.Contains(roots, root => root.Equals(Path.GetPathRoot(entry.Path), StringComparison.OrdinalIgnoreCase));

            if (entry.OriginalPath is null)
            {
                // the aggregate fallback row for a drive that could not be enumerated
                Assert.Contains(roots, root => root.Equals(entry.Path, StringComparison.OrdinalIgnoreCase));
                continue;
            }

            Assert.True(Path.IsPathFullyQualified(entry.OriginalPath));
            Assert.Contains(@"$Recycle.Bin", entry.Path, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var drive in result.RecycleBinDrives ?? [])
        {
            Assert.True(drive.ListedCount <= drive.FoundCount);
            Assert.Contains(roots, root => root.Equals(drive.Root, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// End-to-end proof that the recycle bin's age filter actually reaches <c>ScanAsync</c>: an entry this
    /// test fabricates itself has an age of zero, so a minimum of one day must hide it, and a minimum of
    /// zero (the filter off) must show it again. This fix: this used to recycle a real file into the
    /// HOST's real bin and assert against the unfiltered scan of it, which asserted something the
    /// production code cannot promise (CleanupService keeps only its biggest 500 rows per drive, so on a
    /// host whose real bin already holds more than that the smallest file is always dropped) and left the
    /// file behind. It now builds a fake drive root and a fake "$Recycle.Bin" folder under it (same
    /// fabricate-your-own-directory style as <see cref="_root"/> above) and points
    /// <see cref="CleanupService.RecycleBinDriveRootsOverride"/> (the seam this fix added) at it, so the
    /// scan never reads the host's real bin at all. The smoke test above is still the one real-machine
    /// proof that the real bin's own enumeration and shell fallback work.
    /// </summary>
    [Fact]
    public async Task ScanAsync_hides_a_freshly_recycled_file_once_a_minimum_age_is_set()
    {
        var ownSid = RecycleBinScanner.TryGetOwnSid();
        Assert.NotNull(ownSid);

        var fakeDriveRoot = Path.Combine(Path.GetTempPath(), "wu-recyclebin-age-" + Guid.NewGuid());
        var binFolder = RecycleBinScanner.OwnBinFolder(fakeDriveRoot, ownSid!);
        Directory.CreateDirectory(binFolder);

        try
        {
            const string originalPath = @"C:\wu-recyclebin-age-test.txt";
            File.WriteAllText(Path.Combine(binFolder, "$RAGE0001.txt"), "x");
            File.WriteAllBytes(
                Path.Combine(binFolder, "$IAGE0001.txt"),
                FakeRecycleBinIndexEntry(sizeBytes: 1, DateTimeOffset.UtcNow, originalPath));

            CleanupService.RecycleBinDriveRootsOverride = [(fakeDriveRoot, "Fake")];
            try
            {
                var target = new CleanupTarget(
                    "recycle-bin", "x", "y", CleanupKind.RecycleBin, DefaultEnabled: false,
                    RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "x");

                var service = new CleanupService(_logging);

                var filtered = await service.ScanAsync(target, CancellationToken.None, recycleBinMinAgeDays: 1);
                Assert.DoesNotContain(
                    filtered.Entries ?? [], entry => string.Equals(entry.OriginalPath, originalPath, StringComparison.OrdinalIgnoreCase));

                var unfiltered = await service.ScanAsync(target, CancellationToken.None, recycleBinMinAgeDays: 0);
                Assert.Contains(
                    unfiltered.Entries ?? [], entry => string.Equals(entry.OriginalPath, originalPath, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                CleanupService.RecycleBinDriveRootsOverride = RecycleBinIsolation.NoDrives;
            }
        }
        finally
        {
            Directory.Delete(fakeDriveRoot, recursive: true);
        }
    }

    /// <summary>An index file that cannot be parsed is reported on the drive summary, because the unreadable
    /// index may stand for an item that is not on the list. Same fake-bin setup as the age filter test
    /// above; the plan decision itself is proven in RecycleBinSkippedIndexTests, since a fake drive root
    /// cannot be matched to entry paths.</summary>
    [Fact]
    public async Task A_scan_of_a_bin_with_an_unparseable_index_reports_it_on_the_drive_summary()
    {
        var ownSid = RecycleBinScanner.TryGetOwnSid();
        Assert.NotNull(ownSid);

        var fakeDriveRoot = Path.Combine(Path.GetTempPath(), "wu-recyclebin-skipped-" + Guid.NewGuid());
        var binFolder = RecycleBinScanner.OwnBinFolder(fakeDriveRoot, ownSid!);
        Directory.CreateDirectory(binFolder);

        try
        {
            File.WriteAllText(Path.Combine(binFolder, "$RSKP0001.txt"), "x");
            File.WriteAllBytes(
                Path.Combine(binFolder, "$ISKP0001.txt"),
                FakeRecycleBinIndexEntry(sizeBytes: 1, DateTimeOffset.UtcNow, @"C:\wu-recyclebin-skip-test.txt"));
            File.WriteAllText(Path.Combine(binFolder, "$RSKP0002.txt"), "y");
            File.WriteAllBytes(Path.Combine(binFolder, "$ISKP0002.txt"), [1, 2, 3]);

            CleanupService.RecycleBinDriveRootsOverride = [(fakeDriveRoot, "Fake")];
            try
            {
                var target = new CleanupTarget(
                    "recycle-bin", "x", "y", CleanupKind.RecycleBin, DefaultEnabled: false,
                    RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "x");

                var scan = await new CleanupService(_logging).ScanAsync(target, CancellationToken.None);

                var drive = Assert.Single(scan.RecycleBinDrives!);
                Assert.Equal(1, drive.SkippedIndexCount);
                Assert.Equal(drive.FoundCount, drive.ListedCount); // only the skipped index stands between this drive and the shell path
            }
            finally
            {
                CleanupService.RecycleBinDriveRootsOverride = RecycleBinIsolation.NoDrives;
            }
        }
        finally
        {
            Directory.Delete(fakeDriveRoot, recursive: true);
        }
    }

    /// <summary>
    /// <see cref="CleanupService.RecycleBinDriveRootsOverride"/> is documented as steering only the scan,
    /// but <c>EmptyRecycleBin</c> used to re-scan through the very same seam and would have carried a faked
    /// drive root straight into the shell's whole-bin delete call. Proves the fail-closed guard: while the
    /// override is set, cleaning a recycle-bin target refuses outright rather than acting on it.
    /// </summary>
    [Fact]
    public async Task CleanAsync_for_recycle_bin_refuses_while_the_scan_only_override_is_set()
    {
        CleanupService.RecycleBinDriveRootsOverride = [(Path.GetTempPath(), "Fake")];
        try
        {
            var target = new CleanupTarget(
                "recycle-bin", "x", "y", CleanupKind.RecycleBin, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "x");

            var service = new CleanupService(_logging);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.CleanAsync(target, progress: null, CancellationToken.None));
        }
        finally
        {
            CleanupService.RecycleBinDriveRootsOverride = RecycleBinIsolation.NoDrives;
        }
    }

    private static (string Root, string Label) SmallestRealBinDrive()
    {
        var sid = RecycleBinScanner.TryGetOwnSid();
        var drives = DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady).ToList();
        Assert.NotEmpty(drives);

        int BinSize(DriveInfo drive)
        {
            var folder = sid is null ? null : RecycleBinScanner.OwnBinFolder(drive.RootDirectory.FullName, sid);
            return folder is not null && Directory.Exists(folder)
                ? Directory.EnumerateFileSystemEntries(folder, "$I*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }).Count()
                : 0;
        }

        var smallest = drives.MinBy(BinSize)!;
        return (smallest.RootDirectory.FullName, smallest.Name);
    }

    /// <summary>A minimal version-2 "$I" index entry, the same byte layout Windows itself writes and
    /// <see cref="RecycleBinIndexParserTests"/> proves the parser against.</summary>
    private static byte[] FakeRecycleBinIndexEntry(long sizeBytes, DateTimeOffset deletedAt, string originalPath)
    {
        var pathBytes = Encoding.Unicode.GetBytes(originalPath + "\0");
        var buffer = new byte[28 + pathBytes.Length];
        BitConverter.GetBytes(2L).CopyTo(buffer, 0);
        BitConverter.GetBytes(sizeBytes).CopyTo(buffer, 8);
        BitConverter.GetBytes(deletedAt.UtcDateTime.ToFileTimeUtc()).CopyTo(buffer, 16);
        BitConverter.GetBytes(originalPath.Length + 1).CopyTo(buffer, 24);
        pathBytes.CopyTo(buffer, 28);
        return buffer;
    }

    // ---- Disk Cleanup parts: measured only, deleting stays with cleanmgr ----

    private static CleanupTarget DiskCleanupRow() => new(
        "disk-cleanup", "x", "y", CleanupKind.DiskCleanup, DefaultEnabled: true,
        RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x", NeedsElevation: true);

    private string PartFolder(string name, params (string File, int Size)[] files)
    {
        var folder = Path.Combine(_root, "parts", name);
        Directory.CreateDirectory(folder);
        foreach (var (file, size) in files)
            File.WriteAllBytes(Path.Combine(folder, file), new byte[size]);

        return folder;
    }

    [Fact]
    public async Task Disk_cleanup_parts_are_measured_only_for_allow_listed_handlers()
    {
        // The table itself: a part exists only for a handler the unattended profile really runs.
        Assert.NotEmpty(CleanupService.DiskCleanupParts);
        foreach (var part in CleanupService.DiskCleanupParts)
            Assert.Contains(part.Handler, CleanupService.SafeVolumeCaches, StringComparer.OrdinalIgnoreCase);

        var delivery = PartFolder("do", ("a.bin", 1000), ("sub-b.bin", 500));
        var archive = PartFolder("wer-archive", ("report1.wer", 200));
        var queue = PartFolder("wer-queue", ("report2.wer", 300));
        var missing = Path.Combine(_root, "parts", "gone");
        var outside = PartFolder("outside-target", ("secret.bin", 9999));
        var link = Path.Combine(_root, "parts", "link");
        TestLinks.CreateJunction(link, outside);

        IReadOnlyList<string> FoldersOf(DiskCleanupPart part) => part.Handler switch
        {
            "Delivery Optimization Files" => [delivery],
            "Windows Error Reporting Files" => [archive, queue, missing, link],
            _ => [],
        };

        try
        {
            var service = new CleanupService(_logging)
            {
                DiskCleanupHandlerPresent = _ => true,
                DiskCleanupFolders = FoldersOf,
            };

            var scan = await service.ScanAsync(DiskCleanupRow(), CancellationToken.None);

            Assert.Equal(2, scan.Entries!.Count);
            var deliveryEntry = scan.Entries.Single(e => e.Type == CleanupEntryType.Cache);
            Assert.Equal(TestSizes.AllocatedUnder(delivery), deliveryEntry.Bytes);
            Assert.Equal(2, deliveryEntry.Files);
            var reports = scan.Entries.Single(e => e.Type == CleanupEntryType.Other);
            Assert.Equal(TestSizes.AllocatedUnder(archive) + TestSizes.AllocatedUnder(queue), reports.Bytes);
            Assert.Equal(2, reports.Files);
            Assert.Equal(TestSizes.AllocatedUnder(delivery) + TestSizes.AllocatedUnder(archive) + TestSizes.AllocatedUnder(queue), scan.Bytes);
            Assert.Equal(4, scan.Files);
            Assert.All(scan.Entries, e => Assert.False(string.IsNullOrWhiteSpace(e.DisplayName)));

            // A handler this Windows build does not have is not run, so it is not measured either.
            var withoutReports = new CleanupService(_logging)
            {
                DiskCleanupHandlerPresent = handler => handler != "Windows Error Reporting Files",
                DiskCleanupFolders = FoldersOf,
            };
            var partial = await withoutReports.ScanAsync(DiskCleanupRow(), CancellationToken.None);
            Assert.Equal(CleanupEntryType.Cache, Assert.Single(partial.Entries!).Type);

            // Nothing in a known folder: no entry, no figure (the row then stays unmeasured).
            var empty = new CleanupService(_logging) { DiskCleanupHandlerPresent = _ => true, DiskCleanupFolders = _ => [missing] };
            var none = await empty.ScanAsync(DiskCleanupRow(), CancellationToken.None);
            Assert.Empty(none.Entries!);
            Assert.Equal(0, none.Bytes);

            // The scan only reads.
            Assert.True(File.Exists(Path.Combine(delivery, "a.bin")));
            Assert.True(File.Exists(Path.Combine(outside, "secret.bin")));
        }
        finally
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
        }
    }

    [Fact]
    public async Task Disk_cleanup_part_with_a_folder_that_cannot_be_listed_stays_unmeasured()
    {
        var archive = PartFolder("wer-archive-ok", ("report1.wer", 200));
        var locked = PartFolder("wer-queue-locked", ("report2.wer", 300));
        var delivery = PartFolder("do-ok", ("a.bin", 1000));

        var service = new CleanupService(_logging)
        {
            DiskCleanupHandlerPresent = _ => true,
            DiskCleanupFolders = part => part.Handler == "Delivery Optimization Files" ? [delivery] : [archive, locked],
            DiskCleanupFolderListable = folder => !string.Equals(folder, locked, StringComparison.OrdinalIgnoreCase),
        };

        var scan = await service.ScanAsync(DiskCleanupRow(), CancellationToken.None);

        // The part with an unlistable folder gives no partial figure; the other part is unaffected.
        var entry = Assert.Single(scan.Entries!);
        Assert.Equal(CleanupEntryType.Cache, entry.Type);
        Assert.Equal(TestSizes.AllocatedUnder(delivery), entry.Bytes);
    }

    [Fact]
    public async Task Disk_cleanup_part_with_an_empty_folder_is_measured_as_zero_and_a_missing_one_is_not()
    {
        var emptyDelivery = PartFolder("do-empty");
        var missing = Path.Combine(_root, "parts", "do-gone");

        var service = new CleanupService(_logging)
        {
            DiskCleanupHandlerPresent = _ => true,
            DiskCleanupFolders = part => part.Handler == "Delivery Optimization Files" ? [emptyDelivery] : [missing],
        };

        var scan = await service.ScanAsync(DiskCleanupRow(), CancellationToken.None);

        // The empty folder is a real measurement (0 B), the missing one gives no entry.
        var entry = Assert.Single(scan.Entries!);
        Assert.Equal(CleanupEntryType.Cache, entry.Type);
        Assert.Equal(0, entry.Bytes);
        Assert.Equal(0, entry.Files);
        Assert.Equal(0, scan.Bytes);

        // Nothing freed by an empty part, and no failure.
        var outcome = service.FreedByParts(scan.Entries!, CancellationToken.None);
        Assert.Equal(0, outcome.FreedBytes);
        Assert.False(outcome.Failed);
    }

    [Fact]
    public async Task Disk_cleanup_part_whose_folder_cannot_be_listed_is_not_measured_as_zero()
    {
        var denied = PartFolder("do-denied", ("a.bin", 1000));
        var emptyReadable = PartFolder("wer-empty");
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var rule = new System.Security.AccessControl.FileSystemAccessRule(
            user, System.Security.AccessControl.FileSystemRights.ListDirectory,
            System.Security.AccessControl.AccessControlType.Deny);
        var info = new DirectoryInfo(denied);
        var security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);
        try
        {
            var service = new CleanupService(_logging)
            {
                DiskCleanupHandlerPresent = _ => true,
                DiskCleanupFolders = part => part.Handler switch
                {
                    "Delivery Optimization Files" => [denied],
                    "Windows Error Reporting Files" => [emptyReadable],
                    _ => [],
                },
            };

            var scan = await service.ScanAsync(DiskCleanupRow(), CancellationToken.None);

            // The folder this account cannot list gives no entry; the empty readable one is still a real 0 B.
            var entry = Assert.Single(scan.Entries!);
            Assert.Equal(CleanupEntryType.Other, entry.Type);
            Assert.Equal(0, entry.Bytes);
        }
        finally
        {
            security = info.GetAccessControl();
            security.RemoveAccessRule(rule);
            info.SetAccessControl(security);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stopped_or_timed_out_disk_cleanup_still_counts_what_it_removed(bool stopped)
    {
        var delivery = PartFolder(stopped ? "do-stop" : "do-time");
        var reports = PartFolder(stopped ? "wer-stop" : "wer-time", ("r.wer", 400));
        var service = new CleanupService(_logging)
        {
            DiskCleanupHandlerPresent = _ => true,
            DiskCleanupFolders = part => part.Handler == "Delivery Optimization Files" ? [delivery] : [reports],
        };
        var before = service.MeasureDiskCleanupParts(CancellationToken.None);
        var expected = TestSizes.Allocated(Path.Combine(reports, "r.wer"));
        File.Delete(Path.Combine(reports, "r.wer"));
        var early = new CleanupOutcome(0, 0, 0, WasStopped: stopped, TimedOut: !stopped);

        var outcome = service.AfterEarlyEnd(early, before, null, measureAgain: true);

        Assert.Equal(expected, outcome.FreedBytes);
        Assert.Equal(stopped, outcome.WasStopped);
        Assert.Equal(!stopped, outcome.TimedOut);
        Assert.Equal(0, service.AfterEarlyEnd(early, before, null, measureAgain: false).FreedBytes);
    }

    [Fact]
    public void A_stop_during_the_measure_after_the_time_limit_keeps_the_early_outcome()
    {
        var delivery = PartFolder("do-cancel");
        var reports = PartFolder("wer-cancel", ("r.wer", 400));
        var service = new CleanupService(_logging)
        {
            DiskCleanupHandlerPresent = _ => true,
            DiskCleanupFolders = part => part.Handler == "Delivery Optimization Files" ? [delivery] : [reports],
        };
        var before = service.MeasureDiskCleanupParts(CancellationToken.None);
        File.Delete(Path.Combine(reports, "r.wer"));
        var early = new CleanupOutcome(0, 0, 0, WasStopped: false, TimedOut: true);
        var walked = false;

        var outcome = service.AfterEarlyEnd(
            early, before, _ => { walked = true; return []; }, measureAgain: true, new CancellationToken(canceled: true));

        Assert.False(walked);
        Assert.Equal(0, outcome.FreedBytes);
        Assert.True(outcome.TimedOut);
    }

    [Fact]
    public void Disk_cleanup_freed_is_before_minus_after()
    {
        var delivery = PartFolder("do2", ("a.bin", 1000), ("b.bin", 500));
        var reports = PartFolder("wer2", ("r.wer", 400));
        var service = new CleanupService(_logging)
        {
            DiskCleanupHandlerPresent = _ => true,
            DiskCleanupFolders = part => part.Handler == "Delivery Optimization Files" ? [delivery] : [reports],
        };

        var before = service.MeasureDiskCleanupParts(CancellationToken.None);
        Assert.Equal(TestSizes.AllocatedUnder(delivery) + TestSizes.AllocatedUnder(reports), before.Sum(e => e.Bytes));
        var expectedFreed = TestSizes.Allocated(Path.Combine(delivery, "b.bin")) + TestSizes.Allocated(Path.Combine(reports, "r.wer"));

        // cleanmgr removes one file of the first part and everything of the second; a third thing it cleans
        // elsewhere is not in any part and so is not in the figure.
        File.Delete(Path.Combine(delivery, "b.bin"));
        File.Delete(Path.Combine(reports, "r.wer"));

        var outcome = service.FreedByParts(before, CancellationToken.None);

        Assert.Equal(expectedFreed, outcome.FreedBytes);
        Assert.Equal(2, outcome.DeletedFiles);
        Assert.False(outcome.Failed);
        Assert.Equal(0, outcome.SkippedFiles);
    }

    [Fact]
    public void Disk_cleanup_freed_never_goes_below_zero_for_a_part_that_grew()
    {
        var delivery = PartFolder("do3", ("a.bin", 1000));
        var reports = PartFolder("wer3", ("r.wer", 400));
        var service = new CleanupService(_logging)
        {
            DiskCleanupHandlerPresent = _ => true,
            DiskCleanupFolders = part => part.Handler == "Delivery Optimization Files" ? [delivery] : [reports],
        };

        var before = service.MeasureDiskCleanupParts(CancellationToken.None);
        File.WriteAllBytes(Path.Combine(delivery, "new.bin"), new byte[5000]);
        File.Delete(Path.Combine(reports, "r.wer"));

        Assert.Equal(400, service.FreedByParts(before, CancellationToken.None).FreedBytes);
    }

    [Fact]
    public void Disk_cleanup_with_no_measured_part_reports_nothing_freed()
    {
        var service = new CleanupService(_logging);

        var outcome = service.FreedByParts([], CancellationToken.None);

        Assert.Equal(0, outcome.FreedBytes);
        Assert.False(outcome.Failed);
    }

    // ---- Windows.old: measured read only ----

    private static CleanupTarget WindowsOldRow() => new(
        "windows-old", "x", "y", CleanupKind.DiskCleanup, DefaultEnabled: false,
        RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "x", NeedsElevation: true)
    {
        DiskCleanupHandlers = [CleanupTarget.PreviousInstallationsHandler],
    };

    [Fact]
    public async Task Windows_old_is_measured_from_the_folders_that_exist_and_never_through_a_link()
    {
        var old = PartFolder("Windows.old", ("a.bin", 100_000), ("b.bin", 50_000));
        Directory.CreateDirectory(Path.Combine(old, "sub"));
        File.WriteAllBytes(Path.Combine(old, "sub", "c.bin"), new byte[25_000]);
        var bt = PartFolder("$Windows.~BT", ("d.bin", 30_000));
        var oldOnDisk = TestSizes.AllocatedUnder(old);
        var btOnDisk = TestSizes.AllocatedUnder(bt);
        var gone = Path.Combine(_root, "parts", "$Windows.~WS");
        var outside = PartFolder("outside-old", ("secret.bin", 9999));
        var link = Path.Combine(_root, "parts", "link-old");
        TestLinks.CreateJunction(link, outside);

        try
        {
            var service = new CleanupService(_logging)
            {
                WindowsOldFolders = () => [old, bt, gone, link],
                PreviousInstallationOwner = _ => FakeSystemDrive.InstallerOwner,
            };

            var scan = await service.ScanAsync(WindowsOldRow(), CancellationToken.None);

            Assert.Equal(2, scan.Entries!.Count);
            Assert.Equal(oldOnDisk, scan.Entries.Single(e => e.Path == old).Bytes);
            Assert.Equal(btOnDisk, scan.Entries.Single(e => e.Path == bt).Bytes);
            Assert.Equal(oldOnDisk + btOnDisk, scan.Bytes);
            Assert.Equal("Windows.old", scan.Entries.Single(e => e.Path == old).DisplayName);
            Assert.True(File.Exists(Path.Combine(old, "a.bin")));
            Assert.True(File.Exists(Path.Combine(outside, "secret.bin")));
        }
        finally
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
        }
    }

    [Fact]
    public async Task Without_a_previous_installation_the_row_finds_nothing()
    {
        var service = new CleanupService(_logging) { WindowsOldFolders = () => [Path.Combine(_root, "parts", "no-such-windows-old")] };

        var scan = await service.ScanAsync(WindowsOldRow(), CancellationToken.None);

        Assert.Empty(scan.Entries!);
        Assert.Equal(0, scan.Bytes);
    }

    [Fact]
    public void The_previous_windows_row_is_measured_by_its_own_scan_and_not_by_the_disk_cleanup_parts()
    {
        var old = PartFolder("Windows.old2", ("a.bin", 700_000));
        var onDisk = TestSizes.Allocated(Path.Combine(old, "a.bin"));
        var service = new CleanupService(_logging)
        {
            WindowsOldFolders = () => [old],
            PreviousInstallationOwner = _ => FakeSystemDrive.InstallerOwner,
            DiskCleanupHandlerPresent = _ => true,
            DiskCleanupFolders = _ => [],
        };

        var before = service.MeasureWindowsOld(CancellationToken.None);
        File.Delete(Path.Combine(old, "a.bin"));
        var freed = service.FreedByParts(before, CancellationToken.None, service.MeasureWindowsOld);

        Assert.Equal(onDisk, freed.FreedBytes);
        Assert.Empty(service.MeasureDiskCleanupParts(CancellationToken.None));
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        public List<T> Reports { get; } = [];

        public void Report(T value) => Reports.Add(value);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
