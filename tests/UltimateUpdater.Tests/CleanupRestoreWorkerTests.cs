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
    }

    public void Dispose()
    {
        DriverBackupStaging.ProgramDataRootOverride = null;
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

        public HashSet<string> Existing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public RestoreCreateResult Create(RestoreKeyDto key, LoggingService logging)
        {
            if (Existing.Contains(key.KeyPath))
                return new RestoreCreateResult(RestoreCreateKind.AlreadyPresent);

            Created.Add(key.KeyPath);
            return new RestoreCreateResult(RestoreCreateKind.Created);
        }
    }

    private static RestoreKeyDto Key(string path, params RestoreValueDto[] values) =>
        new() { KeyPath = path, Values = [.. values] };

    private static RestoreValueDto Text(string name, string value) =>
        new() { Name = name, Type = 1, Data = Encoding.Unicode.GetBytes(value + "\0") };

    private CleanupRestoreMessage Restore(FakeStore store, params RestoreKeyDto[] keys) =>
        CleanupRestoreWorker.RestoreRegistry(
            new CleanupRestoreRegistryJob { Keys = [.. keys] }, store, _logging, CancellationToken.None);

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
    public void A_per_user_record_is_refused_by_the_helper_while_a_machine_record_in_the_same_job_restores()
    {
        var store = new FakeStore();

        var result = Restore(store,
            Key($@"{User}\Mine", Text("DisplayName", "Mine")),
            Key($@"{Machine}\Shared", Text("DisplayName", "Shared")));

        Assert.Equal([$@"{Machine}\Shared"], store.Created);
        var refused = Assert.Single(result.Items, i => i.Outcome == "refused");
        Assert.Equal($@"{User}\Mine", refused.Subject);
        Assert.False(string.IsNullOrWhiteSpace(refused.Reason));
        Assert.Equal(1, result.Restored);
    }

    [Fact]
    public async Task A_job_made_only_of_per_user_records_writes_nothing_through_the_whole_pipe_path()
    {
        var store = new FakeStore();
        var job = new CleanupRestoreRegistryJob { Keys = [Key($@"{User}\Mine"), Key($@"{User}\Other", Text("DisplayName", "x"))] };

        var lines = await RunJobAsync(CleanupRestoreWorker.RegistryJobKind, job, store);

        Assert.Empty(store.Created);
        Assert.Equal(2, lines[0].Refused);
        Assert.Equal(0, lines[0].Restored);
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
        var job = new CleanupRestoreRegistryJob { Keys = [Key($@"{Machine}\Good", Text("DisplayName", "Good"))] };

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
    private string MakeBackup(string name, params string[] infs)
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
        }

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
}
