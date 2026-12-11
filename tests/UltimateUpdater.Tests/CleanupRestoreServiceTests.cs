using System.IO;
using System.Text;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Tests;

/// <summary>
/// The app side of "restore from history": the backup is parsed unelevated, only records strictly below an Uninstall
/// root survive, keys that exist today are never part of the job, and a backup is found by NAME only.
/// </summary>
public sealed class CleanupRestoreServiceTests : IDisposable
{
    private const string Uninstall = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string LongUninstall = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "wu-restore-svc-" + Guid.NewGuid().ToString("N"));

    public CleanupRestoreServiceTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string[] Export(params string[] body) =>
        ["Windows Registry Editor Version 5.00", "", .. body];

    private string WriteBackup(string name, params string[] body)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, string.Join("\r\n", Export(body)) + "\r\n", Encoding.Unicode);
        return path;
    }

    [Fact]
    public void A_key_outside_the_uninstall_roots_is_dropped_before_it_can_reach_the_pipe()
    {
        var file = WriteBackup("ultimate updater registry backup 01.02.2026.reg",
            $"[{LongUninstall}\\Good]", "\"DisplayName\"=\"Good\"", "",
            @"[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Evil]", "\"x\"=\"calc.exe\"", "",
            @"[HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\Evil]", "\"ImagePath\"=\"calc.exe\"", "",
            $"[{LongUninstall}\\..\\Run\\Dotdot]", "\"x\"=\"1\"", "",
            $"[{LongUninstall}]", "\"x\"=\"root itself\"");

        var plan = CleanupRestoreService.PlanRegistry(file, _ => false);

        Assert.NotNull(plan);
        var only = Assert.Single(plan.Keys);
        Assert.Equal($@"{Uninstall}\Good", only.KeyPath);
        Assert.All(plan.Keys, k => Assert.Null(CleanupRestoreRules.KeyPathRefusal(k.KeyPath)));
    }

    [Fact]
    public void A_key_that_exists_again_is_never_part_of_the_plan()
    {
        var file = WriteBackup("ultimate updater registry backup 01.02.2026.reg",
            $"[{LongUninstall}\\Back]", "\"DisplayName\"=\"Back\"", "",
            $"[{LongUninstall}\\Missing]", "\"DisplayName\"=\"Missing\"");

        var plan = CleanupRestoreService.PlanRegistry(file, path => path.EndsWith(@"\Back", StringComparison.Ordinal));

        Assert.NotNull(plan);
        Assert.Equal(1, plan.AlreadyPresent);
        var only = Assert.Single(plan.Keys);
        Assert.EndsWith(@"\Missing", only.KeyPath);
        Assert.Equal(["Missing"], plan.Entries);
        Assert.Equal(1, plan.EntryCount);
    }

    [Fact]
    public void Deletion_lines_and_unparsable_values_never_become_records()
    {
        var file = WriteBackup("ultimate updater registry backup 01.02.2026.reg",
            $"[-{LongUninstall}\\Gone]", "",
            $"[{LongUninstall}\\Deleter]", "\"x\"=-", "\"DisplayName\"=\"Deleter\"", "",
            $"[{LongUninstall}\\Broken]", "\"DisplayName\"=\"Broken", "",
            $"[{LongUninstall}\\Fine]", "\"DisplayName\"=\"Fine\"");

        var plan = CleanupRestoreService.PlanRegistry(file, _ => false);

        Assert.NotNull(plan);
        // A key holding a deletion value or an unreadable value is dropped whole, never half restored.
        var only = Assert.Single(plan.Keys);
        Assert.Equal($@"{Uninstall}\Fine", only.KeyPath);
        Assert.DoesNotContain(plan.Keys.SelectMany(k => k.Values), v => v.Name == "x");
    }

    [Fact]
    public void A_file_that_is_not_a_registry_export_gives_no_plan()
    {
        var path = Path.Combine(_folder, "ultimate updater registry backup 01.02.2026.reg");
        File.WriteAllText(path, "MZ not a registry export", Encoding.Unicode);

        Assert.Null(CleanupRestoreService.PlanRegistry(path, _ => false));
        Assert.Null(CleanupRestoreService.PlanRegistry(Path.Combine(_folder, "missing.reg"), _ => false));
    }

    [Fact]
    public void Every_value_type_the_export_writes_round_trips_to_the_same_bytes()
    {
        var file = WriteBackup("ultimate updater registry backup 01.02.2026.reg",
            $"[{LongUninstall}\\Types]",
            "@=\"default \\\"quoted\\\" \\\\ value\"",
            "\"Dword\"=dword:0000002a",
            "\"Bin\"=hex:01,02,ff",
            "\"Expand\"=hex(2):25,00,50,00,25,00,00,00",
            "\"Multi\"=hex(7):61,00,00,00,62,00,00,00,00,00",
            "\"Qword\"=hex(b):2a,00,00,00,00,00,00,00");

        var plan = CleanupRestoreService.PlanRegistry(file, _ => false);

        Assert.NotNull(plan);
        var values = Assert.Single(plan.Keys).Values.ToDictionary(v => v.Name);
        Assert.Equal(1u, values[string.Empty].Type);
        Assert.Equal("default \"quoted\" \\ value\0", Encoding.Unicode.GetString(values[string.Empty].Data));
        Assert.Equal(4u, values["Dword"].Type);
        Assert.Equal([0x2a, 0, 0, 0], values["Dword"].Data);
        Assert.Equal(3u, values["Bin"].Type);
        Assert.Equal([1, 2, 0xff], values["Bin"].Data);
        Assert.Equal(2u, values["Expand"].Type);
        Assert.Equal(7u, values["Multi"].Type);
        Assert.Equal(11u, values["Qword"].Type);
    }

    [Fact]
    public void A_value_type_that_is_not_restored_drops_its_key()
    {
        var file = WriteBackup("ultimate updater registry backup 01.02.2026.reg",
            $"[{LongUninstall}\\Link]", "\"SymbolicLinkValue\"=hex(6):01,02", "",
            $"[{LongUninstall}\\Fine]", "\"DisplayName\"=\"Fine\"");

        var plan = CleanupRestoreService.PlanRegistry(file, _ => false);

        Assert.NotNull(plan);
        Assert.Equal([$@"{Uninstall}\Fine"], plan.Keys.Select(k => k.KeyPath).ToArray());
    }

    [Fact]
    public void A_plan_over_the_key_cap_sends_the_cap_and_counts_the_rest_as_deferred()
    {
        var keys = Enumerable.Range(0, CleanupRestoreRules.MaxKeys + 7)
            .Select(i => new RestoreKeyDto { KeyPath = $@"{Uninstall}\K{i}", Values = [] })
            .ToList();

        var plan = CleanupRestoreService.Plan(keys, _ => false);

        Assert.Equal(CleanupRestoreRules.MaxKeys, plan.Keys.Count);
        Assert.Equal(7, plan.Deferred);
    }

    [Fact]
    public void The_confirmation_names_the_program_not_the_key()
    {
        var key = new RestoreKeyDto
        {
            KeyPath = $@"{Uninstall}\{{GUID}}",
            Values = [new RestoreValueDto { Name = "DisplayName", Type = 1, Data = Encoding.Unicode.GetBytes("My Program\0") }],
        };

        Assert.Equal("My Program", CleanupRestoreService.DisplayNameOf(key));
        Assert.Equal("{GUID}", CleanupRestoreService.DisplayNameOf(new RestoreKeyDto { KeyPath = key.KeyPath }));
    }

    [Theory]
    [InlineData("ultimate updater registry backup 01.02.2026.reg", true)]
    [InlineData("ultimate updater registry backup 01.02.2026 13-45 (2).reg", true)]
    [InlineData("..\\ultimate updater registry backup 01.02.2026.reg", false)]
    [InlineData("C:\\Windows\\ultimate updater registry backup 01.02.2026.reg", false)]
    [InlineData("ultimate updater registry backup 01.02.2026.reg\n", false)]
    [InlineData("evil.reg", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_backup_file_name_is_accepted_as_a_reference(string? name, bool expected) =>
        Assert.Equal(expected, CleanupRestoreService.IsRegistryBackupName(name));

    [Fact]
    public void A_backup_is_found_by_name_inside_the_folder_only()
    {
        var name = "ultimate updater registry backup 01.02.2026.reg";
        Assert.Null(CleanupRestoreService.RegistryBackupFile(_folder, name));

        File.WriteAllText(Path.Combine(_folder, name), "x");
        Assert.Equal(Path.Combine(_folder, name), CleanupRestoreService.RegistryBackupFile(_folder, name));
        Assert.Null(CleanupRestoreService.RegistryBackupFile(_folder, @"..\" + name));
        Assert.Null(CleanupRestoreService.RegistryBackupFile(null, name));
    }

    [Theory]
    [InlineData("2026-02-01_131500", true)]
    [InlineData("2026-02-01_131500\n", false)]
    [InlineData("..", false)]
    [InlineData("..\\2026-02-01_131500", false)]
    [InlineData("C:\\ProgramData\\x", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_staging_folder_name_is_accepted_for_a_driver_backup(string? name, bool expected) =>
        Assert.Equal(expected, DriverBackupStaging.IsStagingName(name));
}
