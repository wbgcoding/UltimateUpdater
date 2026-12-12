using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Tests;

/// <summary>
/// The elevated side of "restore from history". The worker trusts nothing the app sent: every record is checked again
/// against the Uninstall roots, a per-user record needs the signed-in user's account, a key that exists is never
/// written, and a driver backup is found by NAME under the worker's own staging root.
/// </summary>
[Trait("Layer", "Integration")]
[Collection("DriverStaging")]
public sealed class CleanupRestoreWorkerTests : IDisposable
{
    private const string Machine = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string User = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall";

    private readonly string _root = Path.Combine(TestTempRun.Shared.Root, "wu-restore-worker-" + Guid.NewGuid());
    private readonly LoggingService _logging = new();

    public CleanupRestoreWorkerTests()
    {
        Directory.CreateDirectory(_root);
        DriverBackupStaging.ProgramDataRootOverride = _root;
        RegistryMachineBackup.OpenForWriteForTest = RestoreTestData.GrantWrite;
    }

    public void Dispose()
    {
        DriverBackupStaging.ProgramDataRootOverride = null;
        RegistryMachineBackup.OpenForWriteForTest = null;
        DriverCleanupExecutor.PnputilForTest.Value = null;
        GrantFullControl(_root);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeStore : IRestoreRegistryStore
    {
        public List<string> Created { get; } = [];

        public List<RestoreKeyDto> Keys { get; } = [];

        public HashSet<string> Existing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public RestoreCreateResult Create(RestoreKeyDto key, LoggingService logging)
        {
            if (Existing.Contains(key.KeyPath))
                return new RestoreCreateResult(RestoreCreateKind.AlreadyPresent);

            Created.Add(key.KeyPath);
            Keys.Add(key);
            return new RestoreCreateResult(RestoreCreateKind.Created);
        }
    }

    private static RestoreKeyDto Key(string path, params RestoreValueDto[] values) =>
        new() { KeyPath = path, Values = [.. values] };

    private static RestoreValueDto Text(string name, string value) =>
        new() { Name = name, Type = 1, Data = Encoding.Unicode.GetBytes(value + "\0") };

    /// <summary>The record checks every restore runs (the shared code of the worker and the app).</summary>
    private CleanupRestoreMessage Restore(FakeStore store, params RestoreKeyDto[] keys) =>
        CleanupRestoreApply.Run([.. keys], @"HKLM\", "a per-user key is restored by the app itself", store, _logging, CancellationToken.None);

    private static string Backup => RestoreTestData.BackupName;

    /// <summary>Keeps the protected copy for <see cref="Backup"/> and runs the worker's restore for those key paths.</summary>
    private CleanupRestoreMessage WorkerRestore(FakeStore store, RestoreKeyDto[] copy, params string[] paths)
    {
        if (copy.Length > 0)
            Assert.True(RestoreTestData.KeepCopy(Backup, _logging, copy));

        return CleanupRestoreWorker.RestoreRegistry(
            new CleanupRestoreRegistryJob { BackupName = Backup, KeyPaths = [.. paths] }, store, _logging, CancellationToken.None);
    }

    // ---- registry: the roots ----

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Evil")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\Evil")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\..\Run\Evil")]
    [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Evil")]
    [InlineData(@"HKU\.DEFAULT\Software\Evil")]
    [InlineData("")]
    public void A_record_outside_the_uninstall_roots_is_refused_with_its_own_reason_and_nothing_is_written(string path)
    {
        var store = new FakeStore();

        var result = Restore(store, Key(path, Text("DisplayName", "x")));

        Assert.Empty(store.Created);
        Assert.Equal(1, result.Refused);
        Assert.Equal(0, result.Restored);
        var item = Assert.Single(result.Items);
        Assert.Equal("refused", item.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(item.Reason));
    }

    [Fact]
    public void A_good_record_next_to_a_refused_one_still_restores()
    {
        var store = new FakeStore();

        var result = Restore(store,
            Key($@"{Machine}\Good", Text("DisplayName", "Good")),
            Key(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Evil", Text("x", "calc.exe")));

        Assert.Equal([$@"{Machine}\Good"], store.Created);
        Assert.Equal(1, result.Restored);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public void A_value_type_or_size_that_is_not_restored_refuses_its_key()
    {
        var store = new FakeStore();

        var result = Restore(store,
            Key($@"{Machine}\Link", new RestoreValueDto { Name = "SymbolicLinkValue", Type = 6, Data = [1, 2] }),
            Key($@"{Machine}\Huge", new RestoreValueDto { Name = "Blob", Type = 3, Data = new byte[CleanupRestoreRules.MaxValueBytes + 1] }),
            Key($@"{Machine}\Twice", Text("Name", "a"), Text("name", "b")));

        Assert.Empty(store.Created);
        Assert.Equal(3, result.Refused);
    }

    [Fact]
    public void A_key_listed_twice_is_written_once()
    {
        var store = new FakeStore();

        var result = Restore(store, Key($@"{Machine}\Dup"), Key($@"{Machine}\dup"));

        Assert.Single(store.Created);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public void A_job_over_the_key_cap_is_refused_whole()
    {
        var store = new FakeStore();
        var keys = Enumerable.Range(0, CleanupRestoreRules.MaxKeys + 1).Select(i => Key($@"{Machine}\K{i}")).ToArray();

        var result = Restore(store, keys);

        Assert.Empty(store.Created);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public void An_existing_key_is_reported_present_and_never_rewritten()
    {
        var store = new FakeStore();
        store.Existing.Add($@"{Machine}\Back");

        var result = Restore(store, Key($@"{Machine}\Back", Text("DisplayName", "old")));

        Assert.Empty(store.Created);
        Assert.Equal(1, result.AlreadyPresent);
    }

    // ---- registry: the per-user hive is the app's own job ----

    [Fact]
    public void A_per_user_path_is_refused_by_the_helper_while_a_machine_path_in_the_same_job_restores()
    {
        var store = new FakeStore();

        var result = WorkerRestore(store, [Key($@"{Machine}\Shared", Text("DisplayName", "Shared"))], $@"{User}\Mine", $@"{Machine}\Shared");

        Assert.Equal([$@"{Machine}\Shared"], store.Created);
        var refused = Assert.Single(result.Items, i => i.Outcome == "refused");
        Assert.Equal($@"{User}\Mine", refused.Subject);
        Assert.Contains("per-user", refused.Reason);
        Assert.Equal(1, result.Restored);
    }

    [Fact]
    public async Task A_job_made_only_of_per_user_paths_writes_nothing_through_the_whole_pipe_path()
    {
        var store = new FakeStore();
        Assert.True(RestoreTestData.KeepCopy(Backup, _logging, Key($@"{Machine}\Shared")));
        var job = new CleanupRestoreRegistryJob { BackupName = Backup, KeyPaths = [$@"{User}\Mine", $@"{User}\Other"] };

        var lines = await RunJobAsync(CleanupRestoreWorker.RegistryJobKind, job, store);

        Assert.Empty(store.Created);
        Assert.Equal(2, lines[0].Refused);
        Assert.Equal(0, lines[0].Restored);
    }

    [Fact]
    public void A_per_user_record_placed_in_the_copy_is_still_never_restored_by_the_helper()
    {
        var store = new FakeStore();
        var copyText = RestoreTestData.RegText(Key($@"{User}\Mine", Text("DisplayName", "Mine")), Key($@"{Machine}\Shared"));
        Assert.True(RegistryMachineBackup.Keep(Backup, copyText, 5, _logging));

        var result = CleanupRestoreWorker.RestoreRegistry(
            new CleanupRestoreRegistryJob { BackupName = Backup, KeyPaths = [$@"{User}\Mine"] }, store, _logging, CancellationToken.None);

        Assert.Empty(store.Created);
        Assert.Equal(1, result.Refused);
    }

    // ---- registry: the values come from the protected copy, never from the job or the user's file ----

    [Fact]
    public void The_helper_writes_the_values_of_the_protected_copy_for_the_paths_it_was_given()
    {
        var store = new FakeStore();
        var copy = new[]
        {
            Key($@"{Machine}\Good", Text("DisplayName", "Good"), Text("UninstallString", "C:\\Program Files\\Good\\un.exe")),
            Key($@"{Machine}\Other", Text("DisplayName", "Other")),
        };

        var result = WorkerRestore(store, copy, $@"{Machine}\Good");

        Assert.Equal(1, result.Restored);
        var written = Assert.Single(store.Keys);
        Assert.Equal($@"{Machine}\Good", written.KeyPath);
        Assert.Equal(
            "C:\\Program Files\\Good\\un.exe\0",
            Encoding.Unicode.GetString(written.Values.Single(v => v.Name == "UninstallString").Data));
    }

    [Fact]
    public void A_subkey_is_made_only_inside_an_entry_the_same_run_created()
    {
        var store = new FakeStore();

        var result = Restore(
            store,
            Key($@"{Machine}\Fresh\Child", Text("a", "b")),
            Key($@"{Machine}\Fresh", Text("DisplayName", "Fresh")));

        Assert.Equal([$@"{Machine}\Fresh", $@"{Machine}\Fresh\Child"], store.Created);
        Assert.Equal(2, result.Restored);
    }

    [Fact]
    public void A_subkey_of_an_entry_that_exists_is_refused_and_never_written()
    {
        var store = new FakeStore();
        store.Existing.Add($@"{Machine}\Other");

        var result = Restore(
            store,
            Key($@"{Machine}\Other", Text("DisplayName", "Other")),
            Key($@"{Machine}\Other\Planted", Text("a", "b")));

        Assert.Empty(store.Created);
        Assert.Equal(1, result.AlreadyPresent);
        var refused = Assert.Single(result.Items, i => i.Outcome == "refused");
        Assert.Equal($@"{Machine}\Other\Planted", refused.Subject);
        Assert.Contains("program entry", refused.Reason);
    }

    [Fact]
    public void A_subkey_alone_in_a_job_is_refused_even_when_nothing_exists()
    {
        var store = new FakeStore();

        var result = Restore(store, Key($@"{Machine}\Ghost\Deep\Er", Text("a", "b")));

        Assert.Empty(store.Created);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public void A_subkey_is_refused_when_its_entry_failed_to_write()
    {
        var store = new FailingEntryStore();

        var result = CleanupRestoreApply.Run(
            [Key($@"{Machine}\Bad", Text("DisplayName", "Bad")), Key($@"{Machine}\Bad\Child", Text("a", "b"))],
            @"HKLM\", "per-user", store, _logging, CancellationToken.None);

        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.Refused);
        Assert.Empty(store.Created);
    }

    private sealed class FailingEntryStore : IRestoreRegistryStore
    {
        public List<string> Created { get; } = [];

        public RestoreCreateResult Create(RestoreKeyDto key, LoggingService logging) =>
            key.KeyPath.EndsWith(@"\Bad", StringComparison.Ordinal)
                ? new RestoreCreateResult(RestoreCreateKind.Failed, "disk full")
                : new RestoreCreateResult(RestoreCreateKind.Created);
    }

    [Fact]
    public void A_key_the_protected_copy_does_not_hold_is_refused_with_its_own_reason()
    {
        var store = new FakeStore();

        var result = WorkerRestore(store, [Key($@"{Machine}\Good", Text("DisplayName", "Good"))], $@"{Machine}\Planted", $@"{Machine}\Good");

        Assert.Equal([$@"{Machine}\Good"], store.Created);
        var refused = Assert.Single(result.Items, i => i.Outcome == "refused");
        Assert.Equal($@"{Machine}\Planted", refused.Subject);
        Assert.Contains("protected copy", refused.Reason);
    }

    [Fact]
    public void A_backup_without_a_protected_copy_is_refused_whole_and_nothing_is_written()
    {
        var store = new FakeStore();

        var result = WorkerRestore(store, [], $@"{Machine}\Good");

        Assert.Empty(store.Created);
        Assert.Equal(1, result.Refused);
        Assert.Equal(0, result.Restored);
        Assert.Contains("no protected copy", Assert.Single(result.Items).Reason);
    }

    [Fact]
    public void A_tampered_user_backup_has_no_say_in_what_the_helper_restores()
    {
        // The user's own backup file is writable by the signed-in user: a planted entry there must not matter.
        var folder = Path.Combine(_root, "user-backups");
        Directory.CreateDirectory(folder);
        var userFile = Path.Combine(folder, Backup);
        File.WriteAllText(
            userFile,
            RestoreTestData.RegText(Key($@"{Machine}\Planted", Text("DisplayName", "Planted"), Text("QuietUninstallString", "calc.exe"))),
            Encoding.Unicode);
        var store = new FakeStore();

        var result = WorkerRestore(store, [Key($@"{Machine}\Good", Text("DisplayName", "Good"))], $@"{Machine}\Planted");

        Assert.Empty(store.Created);
        Assert.Equal(1, result.Refused);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData(@"..\ultimate updater registry backup 01.02.2026.reg")]
    [InlineData("ultimate updater registry backup 01.02.2026.reg\n")]
    [InlineData(@"C:\Windows\ultimate updater registry backup 01.02.2026.reg")]
    [InlineData("not a backup name.reg")]
    public void A_backup_name_that_is_not_a_backup_name_is_refused(string name)
    {
        var store = new FakeStore();
        Assert.True(RestoreTestData.KeepCopy(Backup, _logging, Key($@"{Machine}\Good")));

        var result = CleanupRestoreWorker.RestoreRegistry(
            new CleanupRestoreRegistryJob { BackupName = name, KeyPaths = [$@"{Machine}\Good"] }, store, _logging, CancellationToken.None);

        Assert.Empty(store.Created);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public void A_folder_a_plain_user_made_first_is_never_trusted_as_the_protected_copy()
    {
        var store = new FakeStore();
        // The first Keep makes the protected root; the planted folder then lies inside it like a user's own would.
        Assert.True(RestoreTestData.KeepCopy("ultimate updater registry backup 01.01.2026.reg", _logging, Key($@"{Machine}\Other")));
        var planted = Path.Combine(RegistryMachineBackup.Root(), RegistryMachineBackup.FolderNameFor(Backup)!);
        Directory.CreateDirectory(planted);
        File.WriteAllText(
            Path.Combine(planted, RegistryMachineBackup.FileName),
            RestoreTestData.RegText(Key($@"{Machine}\Planted", Text("QuietUninstallString", "calc.exe"))), Encoding.Unicode);

        var result = CleanupRestoreWorker.RestoreRegistry(
            new CleanupRestoreRegistryJob { BackupName = Backup, KeyPaths = [$@"{Machine}\Planted"] }, store, _logging, CancellationToken.None);

        Assert.Empty(store.Created);
        Assert.Equal(1, result.Refused);
        Assert.Contains("not trusted", Assert.Single(result.Items).Reason);
    }

    [Fact]
    public void A_job_without_key_paths_or_over_the_cap_is_refused_whole()
    {
        var store = new FakeStore();
        Assert.True(RestoreTestData.KeepCopy(Backup, _logging, Key($@"{Machine}\Good")));
        var many = Enumerable.Range(0, CleanupRestoreRules.MaxKeys + 1).Select(i => $@"{Machine}\K{i}").ToList();

        var none = CleanupRestoreWorker.RestoreRegistry(
            new CleanupRestoreRegistryJob { BackupName = Backup }, store, _logging, CancellationToken.None);
        var over = CleanupRestoreWorker.RestoreRegistry(
            new CleanupRestoreRegistryJob { BackupName = Backup, KeyPaths = many }, store, _logging, CancellationToken.None);

        Assert.Empty(store.Created);
        Assert.Equal(1, none.Refused);
        Assert.Equal(1, over.Refused);
    }

    [Fact]
    public void The_job_carries_a_name_and_paths_and_nothing_else()
    {
        var properties = typeof(CleanupRestoreRegistryJob).GetProperties().Select(p => p.Name).OrderBy(n => n).ToArray();

        Assert.Equal(["BackupName", "KeyPaths"], properties);
    }

    // ---- the protected copy itself ----

    [Fact]
    public void Keeping_a_copy_makes_the_protected_folder_the_helper_then_reads_back()
    {
        var text = RestoreTestData.RegText(
            Key($@"{Machine}\Good", Text("DisplayName", "Good")), Key($@"{User}\Mine", Text("DisplayName", "Mine")));

        Assert.True(RegistryMachineBackup.Keep(Backup, text, 5, _logging));

        Assert.True(RegistryMachineBackup.Exists(Backup));
        var read = RegistryMachineBackup.ReadPinned(Backup, _logging);
        Assert.Equal(RegistryMachineBackup.ReadStatus.Ok, read.Status);
        Assert.Equal([$@"{Machine}\Good"], read.Keys.Select(k => k.KeyPath).ToArray());
        Assert.Equal(RegistryMachineBackup.ReadStatus.Ok, RegistryMachineBackup.ReadForDisplay(Backup).Status);
    }

    [Fact]
    public void An_unknown_backup_has_no_copy_and_a_bad_name_never_reaches_the_disk()
    {
        Assert.False(RegistryMachineBackup.Exists(Backup));
        Assert.Equal(RegistryMachineBackup.ReadStatus.Missing, RegistryMachineBackup.ReadPinned(Backup, _logging).Status);
        Assert.False(RegistryMachineBackup.Keep(@"..\evil.reg", "x", 5, _logging));
        Assert.False(RegistryMachineBackup.Keep(Backup, string.Empty, 5, _logging));
    }

    [Fact]
    public void A_copy_over_the_retention_prunes_the_oldest_and_keeps_the_new_one()
    {
        var names = new[]
        {
            "ultimate updater registry backup 01.01.2026.reg",
            "ultimate updater registry backup 02.01.2026.reg",
            "ultimate updater registry backup 03.01.2026.reg",
        };
        foreach (var name in names)
            Assert.True(RegistryMachineBackup.Keep(name, RestoreTestData.RegText(Key($@"{Machine}\A")), 2, _logging));

        Assert.False(RegistryMachineBackup.Exists(names[0]));
        Assert.True(RegistryMachineBackup.Exists(names[1]));
        Assert.True(RegistryMachineBackup.Exists(names[2]));
    }

    [Fact]
    public void A_copy_of_the_same_name_is_never_replaced()
    {
        var first = RestoreTestData.RegText(Key($@"{Machine}\FirstBackup", Text("DisplayName", "First")));
        var second = RestoreTestData.RegText(Key($@"{Machine}\SecondBackup", Text("DisplayName", "Second")));
        Assert.True(RegistryMachineBackup.Keep(Backup, first, 5, _logging));

        Assert.False(RegistryMachineBackup.Keep(Backup, second, 5, _logging));

        var folder = Path.Combine(RegistryMachineBackup.Root(), RegistryMachineBackup.FolderNameFor(Backup)!);
        var kept = File.ReadAllText(Path.Combine(folder, RegistryMachineBackup.FileName), Encoding.Unicode);
        Assert.Contains("FirstBackup", kept);
        Assert.DoesNotContain("SecondBackup", kept);
    }

    [Fact]
    public async Task A_new_backup_never_takes_the_name_of_an_existing_protected_copy()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "wu-machinecopy-" + Guid.NewGuid());
        try
        {
            // The copy of an earlier backup whose file is gone: it sits under the name today's backup would get.
            var taken = Path.GetFileName(RegistryBackupService.BuildBackupPath(folder));
            var old = RestoreTestData.RegText(Key($@"{Machine}\EarlierBackup", Text("DisplayName", "Earlier")));
            Assert.True(RegistryMachineBackup.Keep(taken, old, 5, _logging));

            var result = await RegistryBackupService.BackupRootsBeforeWriteAsync(
                [WindowsRegistryRoots.Uninstall[0]], folder, 5, _logging, CancellationToken.None, keepMachineUninstallText: true);

            Assert.NotNull(result);
            var name = Path.GetFileName(result.Path);
            Assert.NotEqual(taken, name, StringComparer.OrdinalIgnoreCase);
            Assert.False(RegistryMachineBackup.FolderExists(name));
            Assert.True(RegistryMachineBackup.Keep(name, result.MachineUninstallText!, 5, _logging));

            var oldFile = Path.Combine(RegistryMachineBackup.Root(), RegistryMachineBackup.FolderNameFor(taken)!, RegistryMachineBackup.FileName);
            Assert.Contains("EarlierBackup", File.ReadAllText(oldFile, Encoding.Unicode));
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void The_app_restores_the_user_hive_itself_and_refuses_a_machine_record()
    {
        var store = new FakeStore();

        var result = CleanupRestoreApply.Run(
            [Key($@"{User}\Mine", Text("DisplayName", "Mine")), Key($@"{Machine}\Shared", Text("DisplayName", "Shared"))],
            @"HKCU\", "a machine key is restored by the elevated helper", store, _logging, CancellationToken.None);

        Assert.Equal([$@"{User}\Mine"], store.Created);
        Assert.Equal(1, result.Restored);
        Assert.Equal(1, result.Refused);
    }

    // ---- registry: the real store ----

    [Fact]
    public void A_failed_value_write_removes_the_new_key_through_its_handle()
    {
        var name = "wu-restore-test-" + Guid.NewGuid().ToString("N");
        var sub = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + name;
        try
        {
            var key = Key($@"{User}\{name}", Text("DisplayName", "First"),
                new RestoreValueDto { Name = new string('n', 17000), Type = 4, Data = [1, 0, 0, 0] });

            var result = new RegistryRestoreStore().Create(key, _logging);

            Assert.Equal(RestoreCreateKind.Failed, result.Kind);
            Assert.Null(Registry.CurrentUser.OpenSubKey(sub));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void The_real_store_never_deletes_by_name()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UltimateUpdater.slnx")))
            directory = directory.Parent;

        var source = File.ReadAllText(
            Path.Combine(directory!.FullName, "src", "UltimateUpdater", "Services", "Cleanup", "RegistryRestoreStore.cs"));

        Assert.DoesNotContain(".DeleteSubKey", source);
        Assert.DoesNotContain("RegDeleteKey", source);
        Assert.Contains("NtDeleteKey(handle", source);
    }

    [Fact]
    public void The_real_store_creates_a_missing_key_and_never_overwrites_an_existing_one()
    {
        var name = "wu-restore-test-" + Guid.NewGuid().ToString("N");
        var path = $@"{User}\{name}";
        var sub = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + name;
        try
        {
            var store = new RegistryRestoreStore();
            var key = Key(path, Text("DisplayName", "First"), new RestoreValueDto { Name = "N", Type = 4, Data = [42, 0, 0, 0] });

            var first = store.Create(key, _logging);
            Assert.Equal(RestoreCreateKind.Created, first.Kind);
            using (var made = Registry.CurrentUser.OpenSubKey(sub))
            {
                Assert.NotNull(made);
                Assert.Equal("First", made.GetValue("DisplayName"));
                Assert.Equal(42, made.GetValue("N"));
            }

            var second = store.Create(Key(path, Text("DisplayName", "Second")), _logging);
            Assert.Equal(RestoreCreateKind.AlreadyPresent, second.Kind);
            using var kept = Registry.CurrentUser.OpenSubKey(sub);
            Assert.NotNull(kept);
            Assert.Equal("First", kept.GetValue("DisplayName"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void The_real_store_reports_a_missing_parent_instead_of_creating_one()
    {
        var name = "wu-restore-test-" + Guid.NewGuid().ToString("N");
        var store = new RegistryRestoreStore();

        var result = store.Create(Key($@"{User}\{name}\Child"), _logging);

        Assert.Equal(RestoreCreateKind.ParentMissing, result.Kind);
        Assert.Null(Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + name));
    }

    // ---- the job, end to end through the lines it sends ----

    private static async Task<List<CleanupRestoreMessage>> RunJobAsync(string kind, object payload, FakeStore? store)
    {
        CleanupRestoreWorker.StoreForTest.Value = store;
        using var stream = new MemoryStream();
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
        {
            var element = JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await CleanupRestoreWorker.RunJobAsync(kind, element, writer, "job", new LoggingService(), CancellationToken.None);
        }

        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        return Encoding.UTF8.GetString(stream.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("payload").Deserialize<CleanupRestoreMessage>(options)!)
            .ToList();
    }

    [Fact]
    public async Task The_registry_job_answers_with_one_result_line_and_then_done()
    {
        var store = new FakeStore();
        Assert.True(RestoreTestData.KeepCopy(Backup, _logging, Key($@"{Machine}\Good", Text("DisplayName", "Good"))));
        var job = new CleanupRestoreRegistryJob { BackupName = Backup, KeyPaths = [$@"{Machine}\Good"] };

        var lines = await RunJobAsync(CleanupRestoreWorker.RegistryJobKind, job, store);

        Assert.Equal(["result", "done"], lines.Select(l => l.Type).ToArray());
        Assert.Equal(1, lines[0].Restored);
    }

    [Fact]
    public async Task A_payload_that_is_not_a_job_is_answered_with_a_refusal()
    {
        var lines = await RunJobAsync(CleanupRestoreWorker.RegistryJobKind, "just text", new FakeStore());

        Assert.Equal("done", lines[^1].Type);
        Assert.Equal(1, lines[0].Refused);
    }

    [Fact]
    public void Both_restore_kinds_are_recognised_exclusive_and_share_the_cleanup_lane()
    {
        foreach (var kind in new[] { CleanupRestoreWorker.RegistryJobKind, CleanupRestoreWorker.DriversJobKind })
        {
            Assert.True(ElevatedWorker.IsRecognizedKind(kind));
            Assert.True(ElevatedWorker.IsExclusiveJob(new ElevatedJob { Id = "1", Kind = kind }));
            Assert.Equal("cleanup-registry", ElevatedWorker.LaneNameFor(kind));
        }
    }

    // ---- drivers ----

    private static void GrantFullControl(string root)
    {
        var user = WindowsIdentity.GetCurrent().User;
        if (user is null || !Directory.Exists(root))
            return;

        var rule = new FileSystemAccessRule(
            user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                var info = new DirectoryInfo(dir);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;

                var security = info.GetAccessControl();
                security.AddAccessRule(rule);
                info.SetAccessControl(security);
                foreach (var child in Directory.EnumerateDirectories(dir))
                    pending.Push(child);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>A staging folder made the protected way the cleanup makes it, with one package inside.</summary>
    private string MakeBackup(string name, params string[] infs) => MakeBackup(name, record: true, infs);

    /// <param name="record">Whether the hash list the cleanup writes after an export is written too.</param>
    private string MakeBackup(string name, bool record, params string[] infs)
    {
        using var staging = DriverBackupStaging.PrepareStagingRoot(_logging, folderName: name);
        Assert.NotNull(staging);
        var folder = staging.BackupRoot;

        var info = new DirectoryInfo(folder);
        var me = WindowsIdentity.GetCurrent().User!;
        var rule = new FileSystemAccessRule(
            me, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow);
        var security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);

        foreach (var inf in infs)
        {
            var file = Path.Combine(folder, inf);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "[Version]");
            File.WriteAllText(Path.ChangeExtension(file, ".cat"), "catalog of " + inf);
        }

        if (record)
            Assert.True(DriverBackupHashes.Record(folder, _logging));

        security = info.GetAccessControl();
        security.RemoveAccessRule(rule);
        info.SetAccessControl(security);
        return folder;
    }

    [Theory]
    [InlineData("..")]
    [InlineData(@"..\2026-02-01_131500")]
    [InlineData("2026-02-01_131500\\..\\x")]
    [InlineData(@"C:\Windows")]
    [InlineData("")]
    public async Task A_driver_folder_name_that_is_not_a_staging_name_is_refused_and_pnputil_never_runs(string name)
    {
        var calls = new List<string>();
        DriverCleanupExecutor.PnputilForTest.Value = args =>
        {
            calls.Add(string.Join(' ', args));
            return Task.FromResult(0);
        };

        var result = await CleanupRestoreWorker.RestoreDriversAsync(
            new CleanupRestoreDriversJob { FolderName = name }, _logging, CancellationToken.None);

        Assert.Empty(calls);
        Assert.Equal(1, result.Refused);
        Assert.Equal(0, result.Restored);
    }

    [Fact]
    public async Task A_missing_driver_backup_is_refused()
    {
        var calls = 0;
        DriverCleanupExecutor.PnputilForTest.Value = _ =>
        {
            calls++;
            return Task.FromResult(0);
        };

        var result = await CleanupRestoreWorker.RestoreDriversAsync(
            new CleanupRestoreDriversJob { FolderName = "2026-02-01_131500" }, _logging, CancellationToken.None);

        Assert.Equal(0, calls);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public async Task A_plain_folder_planted_under_a_staging_name_is_refused()
    {
        var calls = 0;
        DriverCleanupExecutor.PnputilForTest.Value = _ =>
        {
            calls++;
            return Task.FromResult(0);
        };

        // Made without the protected ACL and owner the cleanup gives its own folder: someone else's folder.
        var planted = DriverBackupStaging.ResolveExistingPath("2026-02-01_131500");
        Directory.CreateDirectory(planted);
        File.WriteAllText(Path.Combine(planted, "evil.inf"), "[Version]");

        var result = await CleanupRestoreWorker.RestoreDriversAsync(
            new CleanupRestoreDriversJob { FolderName = "2026-02-01_131500" }, _logging, CancellationToken.None);

        Assert.Equal(0, calls);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public async Task A_trusted_driver_backup_installs_each_package_by_the_fixed_pnputil_call()
    {
        var folder = MakeBackup("2026-02-01_131500", @"oem1.inf\oem1.inf", @"oem2.inf\oem2.inf");
        var calls = new List<IReadOnlyList<string>>();
        DriverCleanupExecutor.PnputilForTest.Value = args =>
        {
            calls.Add(args);
            return Task.FromResult(0);
        };

        var result = await CleanupRestoreWorker.RestoreDriversAsync(
            new CleanupRestoreDriversJob { FolderName = "2026-02-01_131500" }, _logging, CancellationToken.None);

        Assert.Equal(2, result.Restored);
        Assert.Equal(0, result.Failed + result.Refused);
        Assert.All(calls, c =>
        {
            Assert.Equal(3, c.Count);
            Assert.Equal("/add-driver", c[0]);
            Assert.StartsWith(folder, c[1], StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(".inf", c[1], StringComparison.OrdinalIgnoreCase);
            Assert.Equal("/install", c[2]);
        });
    }

    [Fact]
    public async Task A_package_pnputil_rejects_is_reported_failed_without_stopping_the_rest()
    {
        MakeBackup("2026-02-01_131500", @"oem1.inf\oem1.inf", @"oem2.inf\oem2.inf");
        var first = true;
        DriverCleanupExecutor.PnputilForTest.Value = _ =>
        {
            var code = first ? 5 : 0;
            first = false;
            return Task.FromResult(code);
        };

        var result = await CleanupRestoreWorker.RestoreDriversAsync(
            new CleanupRestoreDriversJob { FolderName = "2026-02-01_131500" }, _logging, CancellationToken.None);

        Assert.Equal(1, result.Restored);
        Assert.Equal(1, result.Failed);
        Assert.Contains(result.Items, i => i.Outcome == "failed" && i.Reason!.Contains('5'));
    }

    private const string DriverBackupName = "2026-02-01_131500";

    private static string FolderOf(string name) => DriverBackupStaging.ResolveExistingPath(name);

    /// <summary>Runs the driver restore for <see cref="DriverBackupName"/> and answers the result with the pnputil calls it made.</summary>
    private async Task<(CleanupRestoreMessage Result, List<string> Calls)> RestoreDriverBackup()
    {
        var calls = new List<string>();
        DriverCleanupExecutor.PnputilForTest.Value = args =>
        {
            calls.Add(string.Join(' ', args));
            return Task.FromResult(0);
        };

        var result = await CleanupRestoreWorker.RestoreDriversAsync(
            new CleanupRestoreDriversJob { FolderName = DriverBackupName }, _logging, CancellationToken.None);
        return (result, calls);
    }

    private static void OverwriteInProtectedFolder(string file, string text)
    {
        using var grant = RestoreTestData.GrantWrite(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    [Fact]
    public async Task A_driver_backup_without_a_hash_list_is_refused_and_pnputil_never_runs()
    {
        MakeBackup(DriverBackupName, record: false, @"oem1.inf\oem1.inf");

        var (result, calls) = await RestoreDriverBackup();

        Assert.Empty(calls);
        Assert.Equal(1, result.Refused);
        Assert.Contains("hash list", result.Items.Single().Reason);
    }

    [Fact]
    public async Task A_driver_package_whose_inf_changed_after_the_export_is_refused_as_a_whole()
    {
        var folder = MakeBackup(DriverBackupName, @"oem1.inf\oem1.inf", @"oem2.inf\oem2.inf");
        OverwriteInProtectedFolder(Path.Combine(folder, "oem2.inf", "oem2.inf"), "[Version]\nSignature=evil");

        var (result, calls) = await RestoreDriverBackup();

        Assert.Empty(calls);
        Assert.Equal(0, result.Restored);
        Assert.Contains("changed", result.Items.Single().Reason);
    }

    [Fact]
    public async Task A_driver_package_whose_catalog_changed_after_the_export_is_refused()
    {
        var folder = MakeBackup(DriverBackupName, @"oem1.inf\oem1.inf");
        OverwriteInProtectedFolder(Path.Combine(folder, "oem1.inf", "oem1.cat"), "swapped");

        var (result, calls) = await RestoreDriverBackup();

        Assert.Empty(calls);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public async Task An_inf_added_to_the_backup_after_the_export_is_refused()
    {
        var folder = MakeBackup(DriverBackupName, @"oem1.inf\oem1.inf");
        OverwriteInProtectedFolder(Path.Combine(folder, "oem1.inf", "extra.inf"), "[Version]");

        var (result, calls) = await RestoreDriverBackup();

        Assert.Empty(calls);
        Assert.Contains("not part of the backup", result.Items.Single().Reason);
    }

    [Fact]
    public async Task A_driver_backup_whose_parent_folder_lost_its_protection_is_refused()
    {
        MakeBackup(DriverBackupName, @"oem1.inf\oem1.inf");
        var root = Path.GetDirectoryName(FolderOf(DriverBackupName))!;
        var info = new DirectoryInfo(root);
        var security = info.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);

        var (result, calls) = await RestoreDriverBackup();

        Assert.Empty(calls);
        Assert.Equal(1, result.Refused);
    }

    [Fact]
    public void The_export_records_the_hashes_and_a_failed_record_stops_the_removal()
    {
        MakeBackup(DriverBackupName, record: false, @"oem9.inf\oem9.inf");
        var folder = FolderOf(DriverBackupName);

        // The protected folder is not writable for this test user: the list cannot be written, so the export fails.
        Assert.False(DriverBackupHashes.Record(folder, _logging));
        Assert.False(File.Exists(Path.Combine(folder, DriverBackupHashes.ManifestName)));

        DriverBackupHashes.OpenForWriteForTest = RestoreTestData.GrantWrite;
        try
        {
            Assert.True(DriverBackupHashes.Record(folder, _logging));
        }
        finally
        {
            DriverBackupHashes.OpenForWriteForTest = null;
        }

        var lines = File.ReadAllLines(Path.Combine(folder, DriverBackupHashes.ManifestName));
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.Matches("^[0-9a-f]{64}  oem9\\.inf\\\\oem9\\.(inf|cat)$", l));
    }

    [Fact]
    public async Task A_failed_export_leaves_no_unlisted_files_so_the_earlier_packages_still_restore()
    {
        using var staging = DriverBackupStaging.PrepareStagingRoot(_logging, folderName: DriverBackupName);
        Assert.NotNull(staging);
        DriverBackupHashes.OpenForWriteForTest = RestoreTestData.GrantWrite;
        try
        {
            DriverCleanupExecutor.PnputilForTest.Value = args =>
            {
                if (args[0] != "/export-driver")
                    return Task.FromResult(0);

                // The first package exports fine; the second one writes its INF and then runs into the limit.
                // pnputil is handed the package's own folder (args[2]) and writes its files flat into it.
                var folder = args[2];
                Assert.Equal(Path.Combine(staging.BackupRoot, args[1]), folder);
                _ = RestoreTestData.GrantWrite(folder);   // kept: the discard of a failed export must be able to empty the folder
                File.WriteAllText(Path.Combine(folder, args[1]), "[Version]");
                File.WriteAllText(Path.Combine(folder, Path.ChangeExtension(args[1], ".cat")), "cat");
                return Task.FromResult(args[1] == "oem8.inf" ? 5 : 0);
            };

            Assert.True(await DriverCleanupExecutor.ExportPackageAsync("pnputil.exe", "oem7.inf", staging, _logging, CancellationToken.None));
            Assert.False(await DriverCleanupExecutor.ExportPackageAsync("pnputil.exe", "oem8.inf", staging, _logging, CancellationToken.None));
        }
        finally
        {
            DriverBackupHashes.OpenForWriteForTest = null;
        }

        Assert.True(Directory.Exists(Path.Combine(staging.BackupRoot, "oem7.inf")));
        Assert.False(Directory.Exists(Path.Combine(staging.BackupRoot, "oem8.inf")));
        var manifest = DriverBackupHashes.Manifest.Load(staging.BackupRoot);
        Assert.NotNull(manifest);
        var files = DriverBackupHashes.PackageFiles(staging.BackupRoot);
        Assert.Equal(2, files.Count);
        Assert.All(files, f => Assert.Null(manifest!.Check(f)));
    }

    [Fact]
    public async Task Two_packages_with_same_named_files_are_exported_into_their_own_folders_and_both_restore()
    {
        using var staging = DriverBackupStaging.PrepareStagingRoot(_logging, folderName: DriverBackupName);
        Assert.NotNull(staging);
        DriverBackupHashes.OpenForWriteForTest = RestoreTestData.GrantWrite;
        try
        {
            DriverCleanupExecutor.PnputilForTest.Value = args =>
            {
                if (args[0] == "/export-driver")
                {
                    // Both packages ship a file with the same name; pnputil writes it flat into the folder it is given.
                    using var grant = RestoreTestData.GrantWrite(args[2]);
                    File.WriteAllText(Path.Combine(args[2], args[1]), "[Version] " + args[1]);
                    File.WriteAllText(Path.Combine(args[2], "shared.cat"), "catalog of " + args[1]);
                }

                return Task.FromResult(0);
            };

            Assert.True(await DriverCleanupExecutor.ExportPackageAsync("pnputil.exe", "oem7.inf", staging, _logging, CancellationToken.None));
            Assert.True(await DriverCleanupExecutor.ExportPackageAsync("pnputil.exe", "oem8.inf", staging, _logging, CancellationToken.None));
        }
        finally
        {
            DriverBackupHashes.OpenForWriteForTest = null;
        }

        Assert.Equal("catalog of oem7.inf", File.ReadAllText(Path.Combine(staging.BackupRoot, "oem7.inf", "shared.cat")));
        Assert.Equal("catalog of oem8.inf", File.ReadAllText(Path.Combine(staging.BackupRoot, "oem8.inf", "shared.cat")));
        Assert.False(File.Exists(Path.Combine(staging.BackupRoot, "shared.cat")));
        var manifest = DriverBackupHashes.Manifest.Load(staging.BackupRoot);
        Assert.NotNull(manifest);
        var files = DriverBackupHashes.PackageFiles(staging.BackupRoot);
        Assert.Equal(4, files.Count);
        Assert.All(files, f => Assert.Null(manifest!.Check(f)));

        // The restore finds the INF of each package in its subfolder.
        staging.Dispose();
        var (result, calls) = await RestoreDriverBackup();
        Assert.Equal(2, result.Restored);
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public async Task A_failed_export_removes_a_same_named_file_it_rewrote_and_keeps_an_untouched_one()
    {
        using var staging = DriverBackupStaging.PrepareStagingRoot(_logging, folderName: DriverBackupName);
        Assert.NotNull(staging);
        var rewritten = Path.Combine(staging.BackupRoot, "shared.cat");
        var untouched = Path.Combine(staging.BackupRoot, "other.cat");
        using (RestoreTestData.GrantWrite(staging.BackupRoot))
        {
            File.WriteAllText(rewritten, "first export");
            File.WriteAllText(untouched, "first export");
        }

        DriverCleanupExecutor.PnputilForTest.Value = args =>
        {
            if (args[0] == "/export-driver")
            {
                // The second export writes over the same name, then runs into the limit.
                using var grant = RestoreTestData.GrantWrite(staging.BackupRoot);
                File.WriteAllText(rewritten, "half written second export");
                return Task.FromResult(5);
            }

            return Task.FromResult(0);
        };

        DriverBackupHashes.OpenForWriteForTest = RestoreTestData.GrantWrite;
        try
        {
            Assert.False(await DriverCleanupExecutor.ExportPackageAsync("pnputil.exe", "oem8.inf", staging, _logging, CancellationToken.None));
        }
        finally
        {
            DriverBackupHashes.OpenForWriteForTest = null;
        }

        Assert.False(File.Exists(rewritten));
        Assert.True(File.Exists(untouched));
    }

    [Fact]
    public async Task A_package_is_not_removed_when_the_hash_list_of_its_export_cannot_be_written()
    {
        using var staging = DriverBackupStaging.PrepareStagingRoot(_logging, folderName: DriverBackupName);
        Assert.NotNull(staging);
        DriverCleanupExecutor.PnputilForTest.Value = args =>
        {
            if (args[0] == "/export-driver")
            {
                _ = RestoreTestData.GrantWrite(args[2]);   // kept: the discard of a failed export must be able to empty the folder
                File.WriteAllText(Path.Combine(args[2], "oem7.inf"), "[Version]");
            }

            return Task.FromResult(0);
        };

        // The package folder may be made (and cleaned up again), but the list (the second write) cannot be written: no backup to rely on.
        var grants = 0;
        DriverBackupHashes.OpenForWriteForTest = folder => grants++ == 1 ? null : RestoreTestData.GrantWrite(folder);
        try
        {
            Assert.False(await DriverCleanupExecutor.ExportPackageAsync("pnputil.exe", "oem7.inf", staging, _logging, CancellationToken.None));
        }
        finally
        {
            DriverBackupHashes.OpenForWriteForTest = null;
        }

        Assert.False(Directory.Exists(Path.Combine(staging.BackupRoot, "oem7.inf")));

        DriverBackupHashes.OpenForWriteForTest = RestoreTestData.GrantWrite;
        try
        {
            Assert.True(await DriverCleanupExecutor.ExportPackageAsync("pnputil.exe", "oem7.inf", staging, _logging, CancellationToken.None));
        }
        finally
        {
            DriverBackupHashes.OpenForWriteForTest = null;
        }

        Assert.True(File.Exists(Path.Combine(staging.BackupRoot, DriverBackupHashes.ManifestName)));
    }
}
