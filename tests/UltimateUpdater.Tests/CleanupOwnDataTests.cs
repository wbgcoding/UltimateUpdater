using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The rows for this app's own data: old zipped logs, crash dumps, the icon cache, and (unticked) old registry and
/// driver backups. Only the spelled-out folders are ever touched, never today's log, the settings, the histories or the
/// data folder itself.
/// </summary>
public class CleanupOwnDataTests : IDisposable
{
    private static readonly string[] Ids =
        ["app-own-logs", "app-own-crash-dumps", "app-own-icon-cache", "app-own-registry-backups", "app-own-driver-backups"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wu-owndata-test-" + Guid.NewGuid());

    public void Dispose()
    {
        CleanupSafety.OwnDataRootsForTest.Value = null;
        CleanupSafety.OwnPathsOverrideForTest.Value = null;
        TempTreeCleanup.Delete(_root);
    }

    private string Local => Path.Combine(_root, "Local", "UltimateUpdater");

    private string Data => Path.Combine(_root, "Roaming", "UltimateUpdater");

    private CleanupSafety.OwnDataRoots UseRoots()
    {
        var roots = CleanupSafety.OwnDataRoots.TryCreate(Local, Data, Path.Combine(Data, "registry-backups"));
        Assert.NotNull(roots);
        CleanupSafety.OwnDataRootsForTest.Value = roots;
        return roots;
    }

    private static string Aged(string folder, string name, double days)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[100]);
        var moment = DateTime.UtcNow - TimeSpan.FromDays(days);
        File.SetCreationTimeUtc(path, moment);
        File.SetLastWriteTimeUtc(path, moment);
        return path;
    }

    private CleanupTarget Row(string id) => CleanupCatalog.OwnDataTargets(UseRoots()).Single(t => t.Id == id);

    // ---- the rows ----

    [Fact]
    public void Five_rows_in_a_row_in_the_caches_group_all_unelevated()
    {
        UseRoots();
        var catalog = CleanupCatalog.Build().Select(t => t.Id).ToList();
        var first = catalog.IndexOf(Ids[0]);

        Assert.True(first >= 0);
        Assert.Equal(Ids, catalog.Skip(first).Take(Ids.Length));

        var rows = CleanupCatalog.Build().Where(t => Ids.Contains(t.Id)).ToList();
        Assert.All(rows, t =>
        {
            Assert.Equal(CleanupKind.Directories, t.Kind);
            Assert.False(t.NeedsElevation);
            Assert.Equal(CleanupGroupKey.UltimateUpdater, CleanupGroups.For(t));
            Assert.Equal("CleanupAppOwnDataDesc", t.DescriptionKey);
        });
    }

    [Fact]
    public void Logs_crash_files_and_the_icon_cache_are_safe_and_on_with_their_ages()
    {
        var logs = Row("app-own-logs");
        var dumps = Row("app-own-crash-dumps");
        var icons = Row("app-own-icon-cache");

        Assert.All(new[] { logs, dumps, icons }, t =>
        {
            Assert.True(t.DefaultEnabled);
            Assert.Equal(CleanupRiskLevel.Safe, t.RiskLevel);
            Assert.Equal("CleanupAppOwnDataConsequence", t.ConsequenceKey);
        });
        Assert.Equal(TimeSpan.FromDays(30), logs.MinFileAge);
        Assert.Equal(TimeSpan.FromDays(7), dumps.MinFileAge);
        Assert.Null(icons.MinFileAge);
    }

    [Fact]
    public void The_backup_rows_start_unticked_and_say_what_goes_with_them()
    {
        foreach (var id in new[] { "app-own-registry-backups", "app-own-driver-backups" })
        {
            var row = Row(id);

            Assert.False(row.DefaultEnabled);
            Assert.Equal(CleanupRiskLevel.Considered, row.RiskLevel);
            Assert.Equal("CleanupAppOwnDataBackupsConsequence", row.ConsequenceKey);
            Assert.Equal(TimeSpan.FromDays(90), row.MinFileAge);
        }
    }

    [Fact]
    public void The_rows_name_only_the_spelled_out_folders_and_never_the_roots()
    {
        Directory.CreateDirectory(Path.Combine(Local, "logs", "archive"));
        Directory.CreateDirectory(Path.Combine(Local, "cache", "icons"));
        Directory.CreateDirectory(Path.Combine(Data, "registry-backups"));
        Directory.CreateDirectory(Path.Combine(Data, "driver-backups"));
        Directory.CreateDirectory(Path.Combine(Data, "quarantine"));

        var rows = CleanupCatalog.OwnDataTargets(UseRoots());
        var named = rows.SelectMany(t => t.Directories.Concat(t.Files)).ToList();

        Assert.Equal(Path.Combine(Local, "logs", "archive"), Assert.Single(Row("app-own-logs").Directories));
        Assert.Equal(Path.Combine(Local, "cache", "icons"), Assert.Single(Row("app-own-icon-cache").Directories));
        Assert.Equal(Path.Combine(Data, "registry-backups"), Assert.Single(Row("app-own-registry-backups").Directories));
        Assert.Equal(Path.Combine(Data, "driver-backups"), Assert.Single(Row("app-own-driver-backups").Directories));
        Assert.DoesNotContain(named, p => p.Equals(Local, StringComparison.OrdinalIgnoreCase)
                                          || p.Equals(Data, StringComparison.OrdinalIgnoreCase)
                                          || p.Equals(Path.Combine(Local, "logs"), StringComparison.OrdinalIgnoreCase)
                                          || p.Contains("quarantine", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_crash_dump_row_lists_only_the_dumps_beside_the_logs()
    {
        var logs = Path.Combine(Local, "logs");
        var one = Aged(logs, "crash-20260101-101010.dmp", 30);
        var two = Aged(logs, "crash-20260102-101010.dmp", 1);
        Aged(logs, "2026-12-08.log", 30);
        Aged(logs, "notes.dmp", 30);
        Aged(logs, "crash-20260103.txt", 30);
        Aged(Path.Combine(logs, "archive"), "crash-20260104-101010.dmp", 30);

        var row = Row("app-own-crash-dumps");

        Assert.Equal([one, two], row.Files.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Empty(row.Directories);
    }

    [Fact]
    public async Task A_scan_and_a_clean_take_only_the_old_dumps_and_leave_the_logs_and_settings()
    {
        var logs = Path.Combine(Local, "logs");
        var old = Aged(logs, "crash-20260101-101010.dmp", 30);
        var young = Aged(logs, "crash-20260102-101010.dmp", 1);
        var today = Aged(logs, "2026-12-08.log", 30);
        var settings = Aged(Local, "settings.json", 30);
        var row = Row("app-own-crash-dumps");
        var service = new CleanupService(new LoggingService());

        var scan = await service.ScanAsync(row, CancellationToken.None);
        var outcome = await service.CleanAsync(row, null, CancellationToken.None);

        Assert.Equal(1, scan.Files);
        Assert.Equal(1, outcome.DeletedFiles);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.True(File.Exists(today));
        Assert.True(File.Exists(settings));
    }

    [Fact]
    public async Task The_log_row_takes_old_archives_only_and_nothing_else_in_or_around_them()
    {
        var logs = Path.Combine(Local, "logs");
        var archive = Path.Combine(logs, "archive");
        var old = Aged(archive, "2026-01-01.zip", 40);
        var young = Aged(archive, "2026-12-01.zip", 5);
        var stray = Aged(archive, "readme.txt", 40);
        var today = Aged(logs, "2026-12-08.log", 40);
        var settings = Aged(Data, "settings.json", 400);
        var history = Aged(Data, "cleanup-history.json", 400);
        var row = Row("app-own-logs");
        var service = new CleanupService(new LoggingService());

        var scan = await service.ScanAsync(row, CancellationToken.None);
        await service.CleanAsync(row, null, CancellationToken.None);

        Assert.Equal(1, scan.Files);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.True(File.Exists(stray));
        Assert.True(File.Exists(today));
        Assert.True(File.Exists(settings));
        Assert.True(File.Exists(history));
    }

    [Fact]
    public async Task The_registry_backup_row_takes_old_backups_only()
    {
        var backups = Path.Combine(Data, "registry-backups");
        var old = Aged(backups, "ultimate updater registry backup 01.01.2020.reg", 400);
        var young = Aged(backups, "ultimate updater registry backup 01.12.2026.reg", 10);
        var other = Aged(backups, "mine.reg", 400);
        var settings = Aged(Data, "settings.json", 400);
        var row = Row("app-own-registry-backups");
        var service = new CleanupService(new LoggingService());

        await service.CleanAsync(row, null, CancellationToken.None);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(settings));
    }

    [Fact]
    public async Task The_driver_backup_row_empties_old_staged_copies_and_keeps_the_data_folder()
    {
        var staging = Path.Combine(Data, "driver-backups", "2020-01-01_101010");
        var old = Aged(staging, "oem1.inf", 400);
        var young = Aged(Path.Combine(Data, "driver-backups", "2026-12-01_101010"), "oem2.inf", 5);
        var settings = Aged(Data, "settings.json", 400);
        var row = Row("app-own-driver-backups");
        var service = new CleanupService(new LoggingService());

        await service.CleanAsync(row, null, CancellationToken.None);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(young));
        Assert.True(File.Exists(settings));
        Assert.True(Directory.Exists(Path.Combine(Data, "driver-backups")));
    }

    // ---- the allow-list ----

    [Fact]
    public void The_allow_list_refuses_the_data_root_and_everything_next_to_the_spelled_out_folders()
    {
        var roots = UseRoots();

        Assert.True(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "logs", "archive"), roots));
        Assert.True(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "logs", "archive") + Path.DirectorySeparatorChar, roots));
        Assert.True(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "cache", "icons"), roots));
        Assert.True(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Data, "registry-backups"), roots));
        Assert.True(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Data, "driver-backups"), roots));
        Assert.True(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "logs", "crash-20260101-101010.dmp"), roots));

        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Data, roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Local, roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "logs"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "cache"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "logs", "archive", "x"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Data, "quarantine"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Data, "settings.json"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Data, "cleanup-history.json"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "logs", "2026-12-08.log"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "logs", "sub", "crash-1.dmp"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Local, "logs", "crash-1.txt"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(_root, "elsewhere", "registry-backups"), roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(string.Empty, roots));
        Assert.False(CleanupSafety.IsOwnDataCleanupPath(Path.Combine(Data, "registry-backups"), null));
    }

    [Fact]
    public void Roots_need_full_paths_and_the_default_backup_folder_name()
    {
        Assert.Null(CleanupSafety.OwnDataRoots.TryCreate(null, Data, Path.Combine(Data, "registry-backups")));
        Assert.Null(CleanupSafety.OwnDataRoots.TryCreate(Local, "relative", Path.Combine(Data, "registry-backups")));
        Assert.Null(CleanupSafety.OwnDataRoots.TryCreate(Path.GetPathRoot(Local), Data, Path.Combine(Data, "registry-backups")));
        Assert.Null(CleanupSafety.OwnDataRoots.TryCreate(Local, Data, Path.Combine(Data, "my-own-backups")));
        Assert.Null(CleanupSafety.OwnDataRoots.TryCreate(Local, Data, null));
    }

    [Fact]
    public void Only_the_allow_list_gets_a_backup_folder_past_the_name_rule()
    {
        var backups = Path.Combine(@"C:\Users\someone\AppData\Roaming\UltimateUpdater", "registry-backups");

        CleanupSafety.IsSafeToEmpty(backups, out var without);
        CleanupSafety.OwnDataRootsForTest.Value =
            CleanupSafety.OwnDataRoots.TryCreate(@"C:\Users\someone\AppData\Local\UltimateUpdater", @"C:\Users\someone\AppData\Roaming\UltimateUpdater", backups);
        CleanupSafety.IsSafeToEmpty(backups, out var with);
        CleanupSafety.IsSafeToEmpty(Path.GetDirectoryName(backups)!, out var parent);
        CleanupSafety.IsSafeToEmpty(Path.Combine(backups, "sub"), out var below);

        Assert.Equal("not a temp or cache location", without);
        Assert.Equal("does not exist", with);
        Assert.Equal("not a temp or cache location", parent);
        Assert.Equal("not a temp or cache location", below);
    }

    [Fact]
    public void The_file_rules_fit_each_folder()
    {
        UseRoots();
        var archive = Path.Combine(Local, "logs", "archive");
        var backups = Path.Combine(Data, "registry-backups");

        Assert.True(CleanupSafety.IsDeletableFile(archive, Path.Combine(archive, "2026-01-01.zip")));
        Assert.True(CleanupSafety.IsDeletableFile(archive, Path.Combine(archive, "2026-01-01_2.ZIP")));
        Assert.False(CleanupSafety.IsDeletableFile(archive, Path.Combine(archive, "notes.txt")));
        Assert.True(CleanupSafety.IsDeletableFile(backups, Path.Combine(backups, "ultimate updater registry backup 01.01.2020 10-30 (2).reg")));
        Assert.False(CleanupSafety.IsDeletableFile(backups, Path.Combine(backups, "settings.json")));
        Assert.False(CleanupSafety.IsDeletableFile(backups, Path.Combine(backups, "mine.reg")));
        Assert.True(CleanupSafety.IsDeletableFile(Path.Combine(Local, "logs"), Path.Combine(Local, "logs", "crash-20260101-101010.dmp")));
        Assert.False(CleanupSafety.IsDeletableFile(Path.Combine(Local, "logs"), Path.Combine(Local, "logs", "2026-12-08.log")));
        Assert.True(CleanupSafety.IsDeletableFile(Path.Combine(Local, "cache", "icons"), Path.Combine(Local, "cache", "icons", "a.png")));
        Assert.True(CleanupSafety.IsDeletableFile(Path.Combine(_root, "other"), Path.Combine(_root, "other", "x.txt")));
    }

    // ---- a portable copy: the data folder sits inside the program's own folder ----

    /// <summary>The layout of a portable copy: everything under <c>data</c> beside the exe, the program's folder protected as a whole.</summary>
    private (string Exe, string PortableData) UsePortableLayout()
    {
        var exeDir = Path.Combine(_root, "Portable");
        var portableData = Path.Combine(exeDir, "data");
        var roots = CleanupSafety.OwnDataRoots.TryCreate(portableData, portableData, Path.Combine(portableData, "registry-backups"));
        Assert.NotNull(roots);
        CleanupSafety.OwnDataRootsForTest.Value = roots;
        CleanupSafety.OwnPathsOverrideForTest.Value = CleanupSafety.BuildOwnPaths(
            exeDir, Path.Combine(exeDir, "UltimateUpdater.exe"), Path.Combine(_root, "Temp"), []);
        foreach (var folder in roots.CleanableFolders)
            Directory.CreateDirectory(folder);

        Directory.CreateDirectory(Path.Combine(portableData, "logs"));
        return (exeDir, portableData);
    }

    [Fact]
    public void In_a_portable_copy_the_five_rows_folders_pass_the_safety_gate()
    {
        var (_, data) = UsePortableLayout();

        foreach (var folder in new[]
        {
            Path.Combine(data, "logs", "archive"), Path.Combine(data, "cache", "icons"),
            Path.Combine(data, "registry-backups"), Path.Combine(data, "driver-backups"),
        })
        {
            Assert.True(CleanupSafety.IsSafeToEmpty(folder, out var reason), $"{folder}: {reason}");
        }

        var archive = Path.Combine(data, "logs", "archive");
        Assert.True(CleanupSafety.IsDeletableFile(archive, Path.Combine(archive, "2026-01-01.zip")));
        Assert.True(CleanupSafety.IsDeletableFile(Path.Combine(data, "logs"), Path.Combine(data, "logs", "crash-20260101-101010.dmp")));
        Assert.True(CleanupSafety.IsDeletableFile(Path.Combine(data, "cache", "icons"), Path.Combine(data, "cache", "icons", "a.png")));
    }

    [Fact]
    public void In_a_portable_copy_nothing_wider_than_those_folders_is_let_through()
    {
        var (exeDir, data) = UsePortableLayout();

        Assert.False(CleanupSafety.IsSafeToEmpty(exeDir, out _));
        Assert.False(CleanupSafety.IsSafeToEmpty(data, out _));
        Assert.False(CleanupSafety.IsSafeToEmpty(Path.Combine(data, "logs"), out _));
        Assert.False(CleanupSafety.IsSafeToEmpty(Path.Combine(data, "cache"), out _));
        Assert.False(CleanupSafety.IsDeletableFile(Path.Combine(data, "logs"), Path.Combine(data, "logs", "2026-12-08.log")));
        Assert.False(CleanupSafety.IsDeletableFile(data, Path.Combine(data, "settings.json")));
        Assert.False(CleanupSafety.IsDeletableFile(exeDir, Path.Combine(exeDir, "UltimateUpdater.exe")));
        Assert.True(CleanupSafety.IsOwnPathOutsideOwnData(Path.Combine(exeDir, "UltimateUpdater.exe")));
        Assert.True(CleanupSafety.IsOwnPathOutsideOwnData(Path.Combine(data, "logs", "2026-12-08.log")));
    }

    [Fact]
    public void An_own_data_folder_holding_a_protected_path_stays_refused()
    {
        var (_, data) = UsePortableLayout();
        var archive = Path.Combine(data, "logs", "archive");

        // A protected path (an extraction folder, say) that ends up inside the folder keeps the whole folder out.
        CleanupSafety.OwnPathsOverrideForTest.Value = [.. CleanupSafety.OwnPathsOverrideForTest.Value!, Path.Combine(archive, "extract")];

        Assert.False(CleanupSafety.IsSafeToEmpty(archive, out _));
        Assert.False(CleanupSafety.IsDeletableFile(archive, Path.Combine(archive, "2026-01-01.zip")));
    }
}
