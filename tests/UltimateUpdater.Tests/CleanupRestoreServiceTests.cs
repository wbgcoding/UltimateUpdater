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

    /// <summary>The "user profile" the backup-file tests use: the temp folder the test folders live in.</summary>
    private static readonly string TempProfile = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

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

    /// <summary>Plans with the machine records of the same file standing in for the protected copy.</summary>
    private static CleanupRestorePlan? PlanFromFile(string file, Func<string, bool> exists) =>
        CleanupRestoreService.PlanRegistry(file, exists, _ =>
        {
            var parsed = RegistryRestoreParser.ParseFile(file);
            return new RegistryMachineBackup.ReadResult(
                RegistryMachineBackup.ReadStatus.Ok,
                parsed?.Keys.Where(k => k.KeyPath.StartsWith(@"HKLM\", StringComparison.Ordinal)).ToList() ?? []);
        });

    [Fact]
    public void Machine_keys_come_from_the_protected_copy_and_never_from_the_users_own_file()
    {
        var file = WriteBackup("ultimate updater registry backup 01.02.2026.reg",
            $"[{LongUninstall}\\Genuine]", "\"DisplayName\"=\"Genuine\"", "",
            $"[{LongUninstall}\\Planted]", "\"DisplayName\"=\"Planted\"", "\"QuietUninstallString\"=\"calc.exe\"", "",
            @"[HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Mine]", "\"DisplayName\"=\"Mine\"");
        var copy = new RegistryMachineBackup.ReadResult(
            RegistryMachineBackup.ReadStatus.Ok,
            [new RestoreKeyDto { KeyPath = $@"{Uninstall}\Genuine", Values = [] }]);

        var plan = CleanupRestoreService.PlanRegistry(file, _ => false, _ => copy);

        Assert.NotNull(plan);
        Assert.Equal(
            [@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Mine", $@"{Uninstall}\Genuine"],
            plan.Keys.Select(k => k.KeyPath).ToArray());
        Assert.Equal(1, plan.MachineUnavailable);
    }

    [Fact]
    public void A_backup_without_a_protected_copy_plans_no_machine_key_and_counts_them_as_unavailable()
    {
        var file = WriteBackup("ultimate updater registry backup 01.02.2026.reg",
            $"[{LongUninstall}\\A]", "\"DisplayName\"=\"A\"", "",
            $"[{LongUninstall}\\B]", "\"DisplayName\"=\"B\"", "",
            $"[{LongUninstall}\\Back]", "\"DisplayName\"=\"Back\"");

        var plan = CleanupRestoreService.PlanRegistry(
            file, path => path.EndsWith(@"\Back", StringComparison.Ordinal),
            _ => new RegistryMachineBackup.ReadResult(RegistryMachineBackup.ReadStatus.Missing, []));

        Assert.NotNull(plan);
        Assert.Empty(plan.Keys);
        Assert.Equal(2, plan.MachineUnavailable);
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

        var plan = PlanFromFile(file, _ => false);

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

        var plan = PlanFromFile(file, path => path.EndsWith(@"\Back", StringComparison.Ordinal));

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

        var plan = PlanFromFile(file, _ => false);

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

        Assert.Null(PlanFromFile(path, _ => false));
        Assert.Null(PlanFromFile(Path.Combine(_folder, "missing.reg"), _ => false));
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

        var plan = PlanFromFile(file, _ => false);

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

        var plan = PlanFromFile(file, _ => false);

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
    public void A_plan_takes_a_subkey_only_with_an_entry_it_creates_itself()
    {
        var keys = new List<RestoreKeyDto>
        {
            new() { KeyPath = $@"{Uninstall}\Exists\Planted", Values = [] },
            new() { KeyPath = $@"{Uninstall}\Exists", Values = [] },
            new() { KeyPath = $@"{Uninstall}\Gone\Child", Values = [] },
            new() { KeyPath = $@"{Uninstall}\Gone", Values = [] },
            new() { KeyPath = $@"{Uninstall}\Orphan\Child", Values = [] },
        };

        var plan = CleanupRestoreService.Plan(keys, path => path.EndsWith(@"\Exists", StringComparison.Ordinal));

        Assert.Equal([$@"{Uninstall}\Gone", $@"{Uninstall}\Gone\Child"], plan.Keys.Select(k => k.KeyPath));
        Assert.Equal(1, plan.AlreadyPresent);
        Assert.Equal(["Gone"], plan.Entries);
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

    [Fact]
    public void The_plan_carries_hive_and_the_quiet_uninstall_command_of_each_entry()
    {
        static RestoreValueDto Text(string name, string text, int type = 1) =>
            new() { Name = name, Type = (uint)type, Data = Encoding.Unicode.GetBytes(text + "\0") };

        var keys = new List<RestoreKeyDto>
        {
            new()
            {
                KeyPath = $@"{Uninstall}\Both",
                Values = [Text("DisplayName", "Both"), Text("UninstallString", "slow.exe"), Text("QuietUninstallString", "quiet.exe /S", 2)],
            },
            new() { KeyPath = $@"{Uninstall}\Plain", Values = [Text("DisplayName", "Plain"), Text("UninstallString", "a\r\nb\tc.exe")] },
            new() { KeyPath = $@"{Uninstall}\None", Values = [Text("DisplayName", "None")] },
            new() { KeyPath = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Mine", Values = [Text("DisplayName", "Mine")] },
        };

        var plan = CleanupRestoreService.Plan(keys, _ => false);

        Assert.Equal(1, plan.Details.Count(d => !d.Machine));
        Assert.Equal(3, plan.MachineEntryCount);
        Assert.Equal("quiet.exe /S", plan.Details.Single(d => d.Name == "Both").UninstallCommand);
        Assert.Equal("a  b c.exe", plan.Details.Single(d => d.Name == "Plain").UninstallCommand);
        Assert.Null(plan.Details.Single(d => d.Name == "None").UninstallCommand);
        Assert.False(plan.Details.Single(d => d.Name == "Mine").Machine);
    }

    [Fact]
    public void A_very_long_uninstall_command_is_cut_for_the_confirmation()
    {
        var key = new RestoreKeyDto
        {
            KeyPath = $@"{Uninstall}\Long",
            Values = [new RestoreValueDto { Name = "UninstallString", Type = 1, Data = Encoding.Unicode.GetBytes(new string('x', 500) + "\0") }],
        };

        var command = CleanupRestoreService.UninstallCommandOf(key)!;

        Assert.Equal(163, command.Length);
        Assert.EndsWith("...", command);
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
        Assert.Null(CleanupRestoreService.RegistryBackupFile(_folder, name, TempProfile));

        File.WriteAllText(Path.Combine(_folder, name), "x");
        Assert.Equal(Path.Combine(_folder, name), CleanupRestoreService.RegistryBackupFile(_folder, name, TempProfile));
        Assert.Null(CleanupRestoreService.RegistryBackupFile(_folder, @"..\" + name, TempProfile));
        Assert.Null(CleanupRestoreService.RegistryBackupFile(null, name, TempProfile));
    }

    [Fact]
    public void A_backup_folder_outside_the_user_profile_is_never_read()
    {
        var name = "ultimate updater registry backup 01.02.2026.reg";
        File.WriteAllText(Path.Combine(_folder, name), "x");
        var otherProfile = Path.Combine(Path.GetTempPath(), "wu-restore-profile-" + Guid.NewGuid().ToString("N"));

        Assert.Null(CleanupRestoreService.RegistryBackupFile(_folder, name, otherProfile));
        Assert.NotNull(CleanupRestoreService.RegistryBackupFile(_folder, name, TempProfile));
    }

    [Fact]
    public void A_backup_reached_through_a_junction_is_never_read()
    {
        var name = "ultimate updater registry backup 01.02.2026.reg";
        var real = Path.Combine(_folder, "real");
        Directory.CreateDirectory(real);
        File.WriteAllText(Path.Combine(real, name), "x");
        var link = Path.Combine(_folder, "link");
        TestLinks.CreateJunction(link, real);

        try
        {
            Assert.NotNull(CleanupRestoreService.RegistryBackupFile(real, name, TempProfile));
            Assert.Null(CleanupRestoreService.RegistryBackupFile(link, name, TempProfile));
        }
        finally
        {
            Directory.Delete(link);
        }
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
