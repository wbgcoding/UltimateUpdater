using System.IO;
using System.Text;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private const string RegistryAreaId = "registry-orphaned-uninstall";
    private const string BackupName = "ultimate updater registry backup 01.02.2026.reg";
    private const string LongUninstall = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static string LocText(string key, params object[] args) =>
        args.Length == 0 ? LocalizationService.Instance[key] : string.Format(LocalizationService.Instance[key], args);

    /// <summary>A backup folder holding one export with a program entry, one entry that exists again and one key that
    /// is no uninstall entry at all.</summary>
    private static string PlantBackup()
    {
        var folder = TestTempRun.Create("wu-restore-vm-");
        var lines = new[]
        {
            "Windows Registry Editor Version 5.00", "",
            $@"[{LongUninstall}\Gone]", "\"DisplayName\"=\"Gone Program\"", "",
            $@"[{LongUninstall}\Back]", "\"DisplayName\"=\"Back Program\"", "",
            @"[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Evil]", "\"x\"=\"calc.exe\"", "",
        };
        File.WriteAllText(Path.Combine(folder, BackupName), string.Join("\r\n", lines), Encoding.Unicode);
        return folder;
    }

    /// <summary>Stands in for the protected machine copy: the machine records of the export in <paramref name="folder"/>.</summary>
    private static Func<string, RegistryMachineBackup.ReadResult> MachineCopyOf(string folder) => name =>
    {
        var parsed = RegistryRestoreParser.ParseFile(Path.Combine(folder, name));
        return new RegistryMachineBackup.ReadResult(
            RegistryMachineBackup.ReadStatus.Ok,
            parsed!.Keys.Where(k => k.KeyPath.StartsWith(@"HKLM\", StringComparison.Ordinal)).ToList());
    };

    private static CleanupHistoryArea RegistryArea(string? reference = BackupName) =>
        new() { Id = RegistryAreaId, TitleKey = "CleanupGroupRegistry", BackupReference = reference };

    [Fact]
    public async Task Restore_sends_only_the_missing_uninstall_entries_after_the_user_confirms()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = path => path.EndsWith(@"\Back", StringComparison.Ordinal);
        string? asked = null;
        viewModel.ConfirmRestoreOverride = (_, body) =>
        {
            asked = body;
            return true;
        };
        string? sentKind = null;
        CleanupRestoreRegistryJob? sent = null;
        viewModel.RunRestoreJobOverride = (kind, payload, _) =>
        {
            sentKind = kind;
            sent = (CleanupRestoreRegistryJob)payload;
            return Task.FromResult<CleanupRestoreMessage?>(new CleanupRestoreMessage { Type = "result", Restored = 1 });
        };

        var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.Equal(CleanupRestoreWorker.RegistryJobKind, sentKind);
        Assert.Equal(BackupName, sent!.BackupName);
        var key = Assert.Single(sent.KeyPaths);
        Assert.EndsWith(@"\Gone", key);
        Assert.Contains("Gone Program", asked);
        Assert.DoesNotContain("Back Program", asked);
        Assert.Equal(LocText("CleanupRestoreDone", 1, 1), line);
    }

    [Fact]
    public async Task Clean_is_refused_while_a_restore_is_running()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => false;
        var row = Find(viewModel, "thumbnail-cache");
        Give(row, 500);
        SelectOnly(viewModel, row);
        Assert.True(viewModel.CanClean);

        var canCleanChanges = 0;
        viewModel.PropertyChanged += (_, e) => canCleanChanges += e.PropertyName == nameof(CleanupViewModel.CanClean) ? 1 : 0;
        var canCleanDuring = true;
        Task? runDuring = null;
        viewModel.ConfirmRestoreOverride = (_, _) =>
        {
            // The restore is waiting on its question: Clean must not start beside it.
            canCleanDuring = viewModel.CanClean;
            runDuring = viewModel.RunCleanupAsync();
            return false;
        };

        await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.False(canCleanDuring);
        Assert.True(runDuring!.IsCompletedSuccessfully);
        Assert.Equal(CleanupPhase.Choosing, viewModel.Phase);
        Assert.False(viewModel.IsBusy);
        Assert.True(canCleanChanges >= 2, "CanClean is raised when the restore starts and when it ends.");
        Assert.True(viewModel.CanClean);
    }

    [Fact]
    public async Task Restore_is_refused_while_an_automatic_run_holds_the_cleanup_gate_and_holds_it_itself_meanwhile()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => false;
        var asked = 0;
        string? ownerDuringQuestion = null;
        viewModel.ConfirmRestoreOverride = (_, _) =>
        {
            asked++;
            ownerDuringQuestion = CleanupRunGate.Owner;
            return false;
        };

        using (CleanupRunGate.TryEnter("headless:test"))
        {
            var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

            Assert.Equal(LocText("CleanupBusyAutomatic"), line);
            Assert.Equal(0, asked);
        }

        await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.Equal(1, asked);
        Assert.Equal("restore", ownerDuringQuestion);
        Assert.False(CleanupRunGate.IsHeld);
    }

    [Fact]
    public async Task The_confirmation_shows_the_hive_and_uninstall_command_of_each_entry_and_the_machine_count()
    {
        var folder = TestTempRun.Create("wu-restore-vm-");
        var lines = new[]
        {
            "Windows Registry Editor Version 5.00", "",
            $@"[{LongUninstall}\Gone]", "\"DisplayName\"=\"Gone Program\"",
            "\"UninstallString\"=\"C:\\\\Old\\\\unins.exe\"", "\"QuietUninstallString\"=\"C:\\\\Old\\\\unins.exe /S\"", "",
            @"[HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\Mine]", "\"DisplayName\"=\"My Tool\"", "",
        };
        File.WriteAllText(Path.Combine(folder, BackupName), string.Join("\r\n", lines), Encoding.Unicode);
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => false;
        string? asked = null;
        viewModel.ConfirmRestoreOverride = (_, body) =>
        {
            asked = body;
            return false;
        };

        await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.Contains(LocText("CleanupRestoreEntryCommand", "Gone Program", LocText("CleanupRestoreHiveMachine"), @"C:\Old\unins.exe /S"), asked);
        Assert.Contains($"My Tool ({LocText("CleanupRestoreHiveUser")})", asked);
        Assert.Contains(LocText("CleanupRestoreMachineCount", 1), asked);
    }

    [Fact]
    public async Task Restore_never_sends_a_machine_key_only_the_users_own_backup_file_holds()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = _ => new RegistryMachineBackup.ReadResult(RegistryMachineBackup.ReadStatus.Missing, []);
        viewModel.RestoreKeyExistsOverride = path => path.EndsWith(@"\Back", StringComparison.Ordinal);
        var ran = false;
        viewModel.RunRestoreJobOverride = (_, _, _) =>
        {
            ran = true;
            return Task.FromResult<CleanupRestoreMessage?>(null);
        };

        var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.False(ran);
        Assert.Contains(LocText("CleanupRestoreMachineUnavailable", 1), line);
    }

    private sealed class RecordingStore : IRestoreRegistryStore
    {
        public List<string> Created { get; } = [];

        public RestoreCreateResult Create(RestoreKeyDto key, LoggingService logging)
        {
            Created.Add(key.KeyPath);
            return new RestoreCreateResult(RestoreCreateKind.Created);
        }
    }

    [Fact]
    public async Task Restore_writes_the_user_hive_in_the_app_and_sends_only_machine_keys_to_the_helper()
    {
        var folder = TestTempRun.Create("wu-restore-vm-hkcu-");
        const string UserUninstall = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var lines = new[]
        {
            "Windows Registry Editor Version 5.00", "",
            $@"[{LongUninstall}\Gone]", "\"DisplayName\"=\"Gone Program\"", "",
            $@"[{UserUninstall}\Mine]", "\"DisplayName\"=\"Mine Program\"", "",
        };
        File.WriteAllText(Path.Combine(folder, BackupName), string.Join("\r\n", lines), Encoding.Unicode);
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => false;
        viewModel.ConfirmRestoreOverride = (_, _) => true;
        var userStore = new RecordingStore();
        viewModel.RestoreUserStoreOverride = userStore;
        CleanupRestoreRegistryJob? sent = null;
        viewModel.RunRestoreJobOverride = (_, payload, _) =>
        {
            sent = (CleanupRestoreRegistryJob)payload;
            return Task.FromResult<CleanupRestoreMessage?>(new CleanupRestoreMessage { Type = "result", Restored = 1 });
        };

        var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.EndsWith(@"\Mine", Assert.Single(userStore.Created));
        Assert.Equal(BackupName, sent!.BackupName);
        Assert.EndsWith(@"\Gone", Assert.Single(sent.KeyPaths));
        Assert.StartsWith("HKLM", sent.KeyPaths[0]);
        Assert.Equal(LocText("CleanupRestoreDone", 2, 0), line);
    }

    [Fact]
    public async Task A_second_restore_while_one_is_pending_does_nothing()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => false;
        viewModel.ConfirmRestoreOverride = (_, _) => true;
        var jobs = 0;
        var release = new TaskCompletionSource<CleanupRestoreMessage?>();
        viewModel.RunRestoreJobOverride = (_, _, _) =>
        {
            jobs++;
            return jobs == 1 ? release.Task : Task.FromResult<CleanupRestoreMessage?>(new CleanupRestoreMessage { Type = "result", Restored = 1 });
        };

        var first = viewModel.RestoreFromHistoryAsync(RegistryArea());
        for (var wait = 0; wait < 200 && Volatile.Read(ref jobs) == 0; wait++)
            await Task.Delay(50);

        Assert.Equal(1, jobs);

        var second = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.Equal(string.Empty, second);
        Assert.Equal(1, jobs);

        release.SetResult(new CleanupRestoreMessage { Type = "result", Restored = 1 });
        Assert.NotEqual(string.Empty, await first);

        // Once the first one is over, a restore works again.
        await viewModel.RestoreFromHistoryAsync(RegistryArea());
        Assert.Equal(2, jobs);
    }

    [Fact]
    public async Task Restore_does_nothing_when_the_user_declines()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => false;
        viewModel.ConfirmRestoreOverride = (_, _) => false;
        var ran = false;
        viewModel.RunRestoreJobOverride = (_, _, _) =>
        {
            ran = true;
            return Task.FromResult<CleanupRestoreMessage?>(null);
        };

        var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.False(ran);
        Assert.Equal(string.Empty, line);
    }

    [Fact]
    public async Task Restore_sends_nothing_when_every_entry_exists_again()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => true;
        var ran = false;
        viewModel.RunRestoreJobOverride = (_, _, _) =>
        {
            ran = true;
            return Task.FromResult<CleanupRestoreMessage?>(null);
        };

        var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.False(ran);
        Assert.Equal(LocText("CleanupRestoreDone", 0, 2), line);
    }

    [Fact]
    public async Task Restore_names_what_the_helper_refused()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => false;
        viewModel.ConfirmRestoreOverride = (_, _) => true;
        viewModel.RunRestoreJobOverride = (_, _, _) =>
            Task.FromResult<CleanupRestoreMessage?>(new CleanupRestoreMessage { Type = "result", Restored = 1, Refused = 1 });

        var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.Contains(LocText("CleanupRestoreNotDone", 1), line);
    }

    [Fact]
    public async Task Restore_reports_a_missing_backup_and_never_asks()
    {
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [TestTempRun.Create("wu-restore-vm-empty-")];
        var asked = false;
        viewModel.ConfirmRestoreOverride = (_, _) =>
        {
            asked = true;
            return true;
        };

        var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.False(asked);
        Assert.Equal(LocText("CleanupRestoreBackupMissing"), line);
        Assert.False(viewModel.RestoreBackupExists(RegistryArea()));
    }

    [Fact]
    public async Task Restore_reports_a_failure_when_the_helper_cannot_be_reached()
    {
        var folder = PlantBackup();
        var viewModel = Create(CreateSettings());
        viewModel.RestoreBackupFoldersOverride = () => [folder];
        viewModel.RestoreMachineCopyOverride = MachineCopyOf(folder);
        viewModel.RestoreKeyExistsOverride = _ => false;
        viewModel.ConfirmRestoreOverride = (_, _) => true;
        viewModel.RunRestoreJobOverride = (_, _, _) => Task.FromResult<CleanupRestoreMessage?>(null);

        var line = await viewModel.RestoreFromHistoryAsync(RegistryArea());

        Assert.Equal(LocText("CleanupTargetFailed"), line);
    }

    [Theory]
    [InlineData("temp-files")]
    [InlineData("user-temp")]
    public async Task No_other_history_area_has_a_restore(string areaId)
    {
        var viewModel = Create(CreateSettings());
        var ran = false;
        viewModel.RunRestoreJobOverride = (_, _, _) =>
        {
            ran = true;
            return Task.FromResult<CleanupRestoreMessage?>(null);
        };

        var line = await viewModel.RestoreFromHistoryAsync(new CleanupHistoryArea { Id = areaId, TitleKey = "x", BackupReference = BackupName });

        Assert.False(ran);
        Assert.Equal(string.Empty, line);
        Assert.False(CleanupViewModel.HasRestore(areaId));
    }

    [Theory]
    [InlineData(RegistryAreaId, BackupName, BackupName)]
    [InlineData(RegistryAreaId, "..\\" + BackupName, null)]
    [InlineData(RegistryAreaId, "C:\\x\\" + BackupName, null)]
    [InlineData(RegistryAreaId, "evil.reg", null)]
    [InlineData("driver-cleanup", "2026-02-01_131500", "2026-02-01_131500")]
    [InlineData("driver-cleanup", "..", null)]
    [InlineData("driver-cleanup", "C:\\Windows", null)]
    [InlineData("temp-files", "2026-02-01_131500", null)]
    [InlineData(RegistryAreaId, null, null)]
    public void A_history_run_keeps_only_a_backup_name_of_the_right_shape(string areaId, string? reference, string? expected) =>
        Assert.Equal(expected, CleanupViewModel.BackupReferenceFor(areaId, reference));

    [Fact]
    public void The_history_row_shows_the_restore_only_when_the_backup_is_still_there()
    {
        var present = new CleanupHistoryAreaViewModel(RegistryArea(), (_) => Task.FromResult("done"), _ => true);
        var gone = new CleanupHistoryAreaViewModel(RegistryArea(), (_) => Task.FromResult("done"), _ => false);
        var none = new CleanupHistoryAreaViewModel(RegistryArea(null), (_) => Task.FromResult("done"), _ => true);

        Assert.True(present.ShowsRestore);
        Assert.False(present.BackupMissing);
        Assert.False(gone.ShowsRestore);
        Assert.True(gone.BackupMissing);
        Assert.False(none.ShowsRestore);
        Assert.False(none.BackupMissing);
    }

    [Fact]
    public async Task The_history_row_shows_the_line_the_restore_answers()
    {
        var area = new CleanupHistoryAreaViewModel(RegistryArea(), _ => Task.FromResult("3 restored"), _ => true);

        await area.RestoreCommand.ExecuteAsync(null);

        Assert.Equal("3 restored", area.RestoreResult);
        Assert.True(area.HasRestoreResult);
    }
}
