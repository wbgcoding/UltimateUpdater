using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

/// <summary>
/// An unattended cleanup: it resolves a profile or an id list, leaves out what a person has to look at, reaches
/// the elevated helper only as the request allows, never shows a dialog, and shares the run gate with the window.
/// A fake service stands in for the disk, so nothing here deletes a real file.
/// </summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupHeadlessRunnerTests : IDisposable
{
    private const string SafeA = "t-safe-a";
    private const string SafeB = "t-safe-b";
    private const string Red = "t-red";
    private const string Registry = "t-registry";
    private const string Admin = "t-admin";

    private readonly List<IDisposable> _cleanup = [];

    public void Dispose()
    {
        Dialogs.InfoObserverForTests = null;
        Dialogs.WarnObserverForTests = null;
        foreach (var item in _cleanup)
            item.Dispose();
    }

    /// <summary>Measures every area at 1000 bytes and records what was measured and what was cleaned.</summary>
    internal sealed class FakeDiskService(LoggingService logging) : CleanupService(logging)
    {
        public ConcurrentQueue<string> Scanned { get; } = new();

        public ConcurrentQueue<string> Cleaned { get; } = new();

        /// <summary>When set, a clean is a test failure (a preview never deletes).</summary>
        public bool CleanIsForbidden { get; set; }

        public override Task<CleanupScanResult> ScanAsync(
            CleanupTarget target, CancellationToken cancellationToken, int recycleBinMinAgeDays = 0)
        {
            Scanned.Enqueue(target.Id);
            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new CleanupScanResult(1000, 1, 0)
            {
                Entries = [new CleanupEntry($@"C:\fake\{target.Id}\a.tmp", "a.tmp", 1000, 1, now, now, CleanupEntryType.Cache)],
            });
        }

        public override Task<CleanupOutcome> CleanAsync(
            CleanupTarget target, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken,
            PauseGate? pause = null, Models.Settings.RegistryCleanupSettings? registrySettings = null,
            IReadOnlyCollection<string>? selectedLeftoverPaths = null,
            IReadOnlyList<RegistryFinding>? registryFindings = null,
            IReadOnlyCollection<string>? excludedEntryPaths = null,
            bool recycleInsteadOfDelete = false,
            int recycleBinMinAgeDays = 0,
            IReadOnlyCollection<string>? selectedDriverDeviceInstanceIds = null,
            IReadOnlyCollection<string>? selectedDriverPackageNames = null,
            IReadOnlyCollection<string>? selectedPythonVersionPaths = null,
            IReadOnlyCollection<string>? confirmedEntryPaths = null)
        {
            if (CleanIsForbidden)
                throw new InvalidOperationException("A clean ran where none was allowed.");

            Cleaned.Enqueue(target.Id);
            return Task.FromResult(new CleanupOutcome(1000, 1, 0));
        }
    }

    /// <summary>A stand-in for the elevated worker: records each job and answers it with "done".</summary>
    private sealed class HelperStandIn : IDisposable
    {
        private readonly AnonymousPipeServerStream _workerToApp = new(PipeDirection.In);
        private readonly AnonymousPipeServerStream _appToWorker = new(PipeDirection.Out);
        private readonly StreamWriter _replies;
        private readonly StreamReader _commands;
        private readonly Lock _replyLock = new();

        public ConcurrentQueue<string> Commands { get; } = new();

        /// <summary>The payload text of every custom task job, as the worker would have read it.</summary>
        public ConcurrentQueue<string> CustomTaskPayloads { get; } = new();

        public HelperStandIn()
        {
            var workerEnd = new AnonymousPipeClientStream(PipeDirection.Out, _workerToApp.ClientSafePipeHandle);
            _replies = new StreamWriter(workerEnd, new UTF8Encoding(false)) { AutoFlush = true };
            _commands = new StreamReader(
                new AnonymousPipeClientStream(PipeDirection.In, _appToWorker.ClientSafePipeHandle), Encoding.UTF8);
            _ = Task.Run(ServeAsync);
        }

        public void AttachTo(ElevatedHost host) => host.AttachSessionForTest(
            new StreamReader(_workerToApp, Encoding.UTF8),
            new StreamWriter(_appToWorker, new UTF8Encoding(false)) { AutoFlush = true });

        private async Task ServeAsync()
        {
            try
            {
                while (await _commands.ReadLineAsync() is { } line)
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (root.GetProperty("kind").GetString() == "control")
                        continue;

                    var id = root.GetProperty("id").GetString()!;
                    if (root.GetProperty("kind").GetString() == "cleanup-custom-task")
                    {
                        Commands.Enqueue("cleanup-custom-task");
                        CustomTaskPayloads.Enqueue(root.GetProperty("payload").GetRawText());
                        lock (_replyLock)
                        {
                            _replies.WriteLine($"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"result\",\"success\":true,\"taskFiles\":3,\"taskBytes\":4096,\"taskSkippedFiles\":1,\"taskSkippedBytes\":10}}}}");
                            _replies.WriteLine($"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"done\"}}}}");
                        }
                        continue;
                    }

                    var command = root.GetProperty("payload").GetProperty("command").GetString()!;
                    Commands.Enqueue(command);
                    lock (_replyLock)
                    {
                        if (command == "clean")
                            _replies.WriteLine($"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"result\",\"freed\":500,\"files\":1,\"skipped\":0}}}}");

                        _replies.WriteLine($"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"done\"}}}}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // the test is over
            }
        }

        public void Dispose()
        {
            _replies.Dispose();
            _workerToApp.Dispose();
            _appToWorker.Dispose();
        }
    }

    private static CleanupTarget Row(
        string id, CleanupRiskLevel risk = CleanupRiskLevel.Safe, bool admin = false,
        CleanupKind kind = CleanupKind.Directories) =>
        new(id, "SettingsDataFolder", "SettingsDataFolder", kind, true, risk, "SettingsDataFolder", admin);

    private static IReadOnlyList<CleanupTarget> Catalogue() =>
    [
        Row(SafeA), Row(SafeB), Row(Red, CleanupRiskLevel.Risky), Row(Registry, kind: CleanupKind.RegistryCleanup),
        Row(Admin, admin: true),
    ];

    internal sealed class Rig
    {
        public CleanupHeadlessRunner Runner { get; set; } = null!;
        public required FakeDiskService Service { get; init; }
        public required ElevatedHost Host { get; init; }
        public required CleanupProfileStore Profiles { get; init; }
        public required string HistoryPath { get; init; }
        public required LoggingService Logging { get; init; }
        public required CustomCleanupTaskStore Tasks { get; init; }
        public int StartRequests => Volatile.Read(ref _startRequests);

        /// <summary>The short-lived helper a custom task asks for; null makes the factory build a declining one.</summary>
        public Func<ElevatedHost>? Dedicated { get; set; }

        private int _startRequests;

        public void CountStartRequest() => Interlocked.Increment(ref _startRequests);
    }

    /// <summary>The runner over a five-row catalogue. The helper is down and counts every request to start it.</summary>
    private Rig CreateRig()
    {
        // An elevated test runner would skip the elevation path and prove nothing.
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;

        var logging = new LoggingService();
        var folder = TestTempRun.Create("wu-headless-");
        var service = new FakeDiskService(logging);
        var host = new ElevatedHost(logging);
        host.SetRunningForTest(false);
        var settings = new SettingsService(logging, Path.Combine(folder, "settings.json"));
        var historyPath = Path.Combine(folder, "history.json");
        var profiles = new CleanupProfileStore(settings, logging);
        var tasks = new CustomCleanupTaskStore(settings, logging);

        var rig = new Rig
        {
            Service = service,
            Host = host,
            Profiles = profiles,
            HistoryPath = historyPath,
            Logging = logging,
            Tasks = tasks,
        };
        host.EnsureStartedOverrideForTest = _ =>
        {
            rig.CountStartRequest();
            return Task.FromResult(false);
        };

        CleanupViewModel Create()
        {
            var history = new CleanupHistoryService(logging, historyPath);
            var viewModel = new CleanupViewModel(
                service, logging, settings, history: history, elevated: host, catalogBuilder: _ => Catalogue());
            WpfHarness.WaitForCleanupCatalog(viewModel);
            return viewModel;
        }

        ElevatedHost Dedicated()
        {
            if (rig.Dedicated is { } custom)
                return custom();

            var fresh = new ElevatedHost(logging);
            fresh.EnsureStartedOverrideForTest = _ =>
            {
                rig.CountStartRequest();
                return Task.FromResult(false);
            };
            return fresh;
        }

        rig.Runner = new CleanupHeadlessRunner(
            Create, profiles, logging, tasks, new CustomCleanupExecutor(logging), new CleanupHistoryService(logging, historyPath), host,
            dedicatedHost: Dedicated);
        return rig;
    }

    private static Task<T> OnUi<T>(Func<Task<T>> start)
    {
        Task<T>? task = null;
        WpfHarness.OnUiThread(() => task = start());
        return task!;
    }

    private static CleanupRunRequest Request(
        string? profileId = null, string[]? ids = null, CleanupElevationPolicy policy = CleanupElevationPolicy.Never,
        string origin = "test") => new(profileId, ids, policy, BackgroundPriority: false, origin);

    private static Task<CleanupRunReport> Run(Rig rig, CleanupRunRequest request, CancellationToken token = default) =>
        OnUi(() => rig.Runner.RunAsync(request, token)).WaitAsync(TimeSpan.FromSeconds(60));

    [Fact]
    public async Task A_profile_run_ticks_exactly_the_resolved_rows()
    {
        var rig = CreateRig();
        var profile = rig.Profiles.Save("Mine", new Dictionary<string, bool>
        {
            [SafeA] = true,
            [SafeB] = false,
            [Red] = false,
        });

        var report = await Run(rig, Request(profileId: profile.Id));

        Assert.Equal(CleanupRunOutcome.Completed, report.Outcome);
        Assert.Equal([SafeA], report.DoneTargetIds.ToArray());
        Assert.Equal([SafeA], rig.Service.Scanned.ToArray());
        Assert.Equal([SafeA], rig.Service.Cleaned.ToArray());
    }

    [Fact]
    public async Task A_headless_run_really_cleans_its_rows()
    {
        var rig = CreateRig();

        var report = await Run(rig, Request(ids: [SafeA, SafeB]));

        Assert.Equal(CleanupRunOutcome.Completed, report.Outcome);
        Assert.Equal([SafeA, SafeB], rig.Service.Cleaned.Order().ToArray());
        Assert.Equal([SafeA, SafeB], report.DoneTargetIds.Order().ToArray());
        Assert.Equal(2000, report.FreedBytes);
        Assert.Empty(report.NotDone);
    }

    [Fact]
    public async Task A_red_or_hand_picked_row_is_reported_not_done_and_never_run()
    {
        var rig = CreateRig();

        var report = await Run(rig, Request(ids: [SafeA, Red, Registry]));

        Assert.Equal(CleanupRunOutcome.CompletedWithSkips, report.Outcome);
        Assert.Equal([SafeA], rig.Service.Cleaned.ToArray());
        Assert.DoesNotContain(Red, rig.Service.Scanned);
        Assert.DoesNotContain(Registry, rig.Service.Scanned);
        Assert.Equal(
            [Red, Registry],
            report.NotDone.Where(n => n.ReasonKey == CleanupHeadlessRunner.NotAutomaticReasonKey)
                .Select(n => n.TargetId).Order().ToArray());
    }

    [Fact]
    public async Task Never_policy_skips_admin_rows_without_starting_the_helper()
    {
        var rig = CreateRig();

        var report = await Run(rig, Request(ids: [SafeA, Admin], policy: CleanupElevationPolicy.Never));

        Assert.Equal(CleanupRunOutcome.CompletedWithSkips, report.Outcome);
        Assert.Equal(0, rig.StartRequests);
        Assert.Equal([SafeA], rig.Service.Cleaned.ToArray());
        var skipped = Assert.Single(report.NotDone);
        Assert.Equal(Admin, skipped.TargetId);
        Assert.Equal(CleanupHeadlessRunner.NeedsAdminReasonKey, skipped.ReasonKey);
    }

    [Fact]
    public async Task OnlyIfHelperRunning_without_a_helper_skips_admin_rows_and_never_asks()
    {
        var rig = CreateRig();

        var report = await Run(rig, Request(ids: [Admin], policy: CleanupElevationPolicy.OnlyIfHelperRunning));

        Assert.Equal(CleanupRunOutcome.NothingSelected, report.Outcome);
        Assert.Equal(0, rig.StartRequests);
        Assert.Equal(CleanupHeadlessRunner.NeedsAdminReasonKey, Assert.Single(report.NotDone).ReasonKey);
    }

    [Fact]
    public async Task OnlyIfHelperRunning_uses_a_running_helper_with_allowStart_false()
    {
        var rig = CreateRig();
        var helper = new HelperStandIn();
        _cleanup.Add(helper);
        helper.AttachTo(rig.Host);

        var report = await Run(rig, Request(ids: [Admin], policy: CleanupElevationPolicy.OnlyIfHelperRunning));

        Assert.Equal(0, rig.StartRequests);
        Assert.Contains("clean", helper.Commands);
        Assert.Empty(rig.Service.Cleaned);
        Assert.Equal(CleanupRunOutcome.Completed, report.Outcome);
        Assert.Equal(500, report.FreedBytes);
        Assert.Equal([Admin], report.DoneTargetIds.ToArray());
    }

    [Fact]
    public async Task A_second_run_while_the_gate_is_held_returns_Busy()
    {
        var rig = CreateRig();
        using var lease = CleanupRunGate.TryEnter("test-holder");
        Assert.NotNull(lease);

        var report = await Run(rig, Request(ids: [SafeA]));

        Assert.Equal(CleanupRunOutcome.Busy, report.Outcome);
        Assert.Empty(rig.Service.Scanned);
        Assert.Empty(rig.Service.Cleaned);
    }

    [Fact]
    public async Task The_gate_is_free_again_after_a_run()
    {
        var rig = CreateRig();

        await Run(rig, Request(ids: [SafeA]));

        Assert.False(CleanupRunGate.IsHeld);
    }

    [Fact]
    public async Task The_window_run_shows_the_busy_message_while_a_headless_run_holds_the_gate()
    {
        var rig = CreateRig();
        var shown = new List<string>();
        Dialogs.InfoObserverForTests = shown.Add;
        using var lease = CleanupRunGate.TryEnter("headless:test");
        Assert.NotNull(lease);

        CleanupViewModel? viewModel = null;
        WpfHarness.OnUiThread(() =>
        {
            viewModel = new CleanupViewModel(
                rig.Service, rig.Logging, new SettingsService(rig.Logging, Path.Combine(TestTempRun.Create("wu-headless-w-"), "settings.json")),
                catalogBuilder: _ => Catalogue());
            WpfHarness.WaitForCleanupCatalog(viewModel);
            viewModel.Items.First(i => i.Target.Id == SafeA).IsSelected = true;
        });

        await OnUi(async () =>
        {
            await viewModel!.RunCleanupAsync();
            return 0;
        }).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal([LocalizationService.Instance["CleanupBusyAutomatic"]], shown);
        Assert.Empty(rig.Service.Cleaned);
        Assert.Equal(CleanupPhase.Choosing, viewModel!.Phase);
    }

    [Fact]
    public async Task Unattended_never_calls_Dialogs()
    {
        var rig = CreateRig();
        var shown = new List<string>();
        Dialogs.InfoObserverForTests = shown.Add;
        Dialogs.WarnObserverForTests = shown.Add;

        await Run(rig, Request(ids: [SafeA, Red, Admin], policy: CleanupElevationPolicy.PromptAllowed));
        await Run(rig, Request(ids: [SafeA, Admin], policy: CleanupElevationPolicy.Never));

        Assert.Empty(shown);
    }

    [Fact]
    public async Task The_history_entry_carries_the_origin()
    {
        var rig = CreateRig();

        await Run(rig, Request(ids: [SafeA], origin: "schedule:nightly"));

        var entry = Assert.Single(new CleanupHistoryService(rig.Logging, rig.HistoryPath).Load());
        Assert.Equal("schedule:nightly", entry.Origin);
        Assert.Equal(1000, entry.FreedBytes);
    }

    [Fact]
    public async Task Unknown_profile_returns_ProfileNotFound()
    {
        var rig = CreateRig();

        var report = await Run(rig, Request(profileId: "does-not-exist"));

        Assert.Equal(CleanupRunOutcome.ProfileNotFound, report.Outcome);
        Assert.Empty(rig.Service.Scanned);
        Assert.False(CleanupRunGate.IsHeld);
    }

    [Fact]
    public async Task Nothing_resolved_returns_NothingSelected_and_unknown_ids_are_ignored()
    {
        var rig = CreateRig();

        var report = await Run(rig, Request(ids: ["no-such-row"]));

        Assert.Equal(CleanupRunOutcome.NothingSelected, report.Outcome);
        Assert.Empty(rig.Service.Scanned);
    }

    [Fact]
    public async Task A_cancelled_token_ends_the_run_as_Stopped_and_frees_the_gate()
    {
        var rig = CreateRig();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var report = await Run(rig, Request(ids: [SafeA]), cancelled.Token);

        Assert.Equal(CleanupRunOutcome.Stopped, report.Outcome);
        Assert.Empty(rig.Service.Cleaned);
        Assert.False(CleanupRunGate.IsHeld);
    }

    private static Task<CleanupPreview> Preview(Rig rig, CleanupRunRequest request) =>
        OnUi(() => rig.Runner.PreviewAsync(request, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(60));

    [Fact]
    public async Task Preview_measures_without_deleting_anything()
    {
        var rig = CreateRig();
        rig.Service.CleanIsForbidden = true;

        var preview = await Preview(rig, Request(ids: [SafeA, SafeB]));

        Assert.Equal(CleanupRunOutcome.Completed, preview.Outcome);
        Assert.Equal(2000, preview.FoundBytes);
        Assert.Equal([SafeA, SafeB], preview.Rows.Select(r => r.TargetId).Order().ToArray());
        Assert.All(preview.Rows, r =>
        {
            Assert.True(r.WillRun);
            Assert.Equal(1000, r.Bytes);
            Assert.False(string.IsNullOrWhiteSpace(r.Title));
        });
        Assert.Empty(preview.NotDone);
        Assert.Empty(rig.Service.Cleaned);
        Assert.Empty(new CleanupHistoryService(rig.Logging, rig.HistoryPath).Load());
        Assert.False(CleanupRunGate.IsHeld);
    }

    [Fact]
    public async Task Preview_marks_admin_rows_that_would_be_skipped()
    {
        var rig = CreateRig();
        rig.Service.CleanIsForbidden = true;

        var preview = await Preview(rig, Request(ids: [SafeA, Admin, Red], policy: CleanupElevationPolicy.Never));

        Assert.Equal(CleanupRunOutcome.CompletedWithSkips, preview.Outcome);
        Assert.Equal(1000, preview.FoundBytes);
        Assert.True(preview.Rows.Single(r => r.TargetId == SafeA).WillRun);
        var admin = preview.Rows.Single(r => r.TargetId == Admin);
        Assert.False(admin.WillRun);
        Assert.True(admin.NeedsElevation);
        Assert.False(preview.Rows.Single(r => r.TargetId == Red).WillRun);
        Assert.Equal(
            [Admin, Red],
            preview.NotDone.Select(n => n.TargetId).Order().ToArray());
        Assert.DoesNotContain(Admin, rig.Service.Scanned);
        Assert.Equal(0, rig.StartRequests);
    }

    [Fact]
    public async Task Preview_and_a_run_with_the_same_request_agree()
    {
        var rig = CreateRig();
        var request = Request(ids: [SafeA, SafeB]);

        var preview = await Preview(rig, request);
        var report = await Run(rig, request);

        Assert.Equal(preview.FoundBytes, report.FreedBytes);
        Assert.Equal(preview.Rows.Select(r => r.TargetId).Order(), report.DoneTargetIds.Order());
    }

    [Fact]
    public async Task Preview_returns_Busy_while_the_gate_is_held_and_ProfileNotFound_for_an_unknown_profile()
    {
        var rig = CreateRig();
        using (var lease = CleanupRunGate.TryEnter("test-holder"))
        {
            Assert.NotNull(lease);
            Assert.Equal(CleanupRunOutcome.Busy, (await Preview(rig, Request(ids: [SafeA]))).Outcome);
        }

        var preview = await Preview(rig, Request(profileId: "does-not-exist"));

        Assert.Equal(CleanupRunOutcome.ProfileNotFound, preview.Outcome);
        Assert.Empty(preview.Rows);
        Assert.False(CleanupRunGate.IsHeld);
    }

    [Fact]
    public async Task RunCustomTaskAsync_runs_the_task_and_writes_history()
    {
        var rig = CreateRig();
        var (task, source) = SaveCustomTask(rig, "Old downloads", files: 2);

        var report = await OnUi(() => rig.Runner.RunCustomTaskAsync(task.Id, CancellationToken.None, backgroundPriority: false))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(CleanupRunOutcome.Completed, report.Outcome);
        Assert.Equal(task.Id, report.TaskId);
        Assert.Equal(2, report.Files);
        Assert.True(report.Bytes > 0);
        Assert.Null(report.RefusedReasonKey);
        Assert.Empty(Directory.GetFiles(source));
        var entry = Assert.Single(new CleanupHistoryService(rig.Logging, rig.HistoryPath).Load());
        Assert.Equal("task:" + task.Id, entry.Origin);
        Assert.Equal(report.Bytes, entry.FreedBytes);
        var area = Assert.Single(entry.Areas);
        Assert.Equal("custom:" + task.Id, area.Id);
        Assert.Equal("CustomTaskHistoryTitle", area.TitleKey);
        Assert.Equal(["Old downloads"], area.TitleArguments);
        Assert.Equal(report.Bytes, area.FreedBytes);
        Assert.False(CleanupRunGate.IsHeld);
    }

    [Fact]
    public async Task RunCustomTaskAsync_with_an_unknown_id_touches_nothing()
    {
        var rig = CreateRig();
        var (_, source) = SaveCustomTask(rig, "Kept", files: 1);

        var report = await OnUi(() => rig.Runner.RunCustomTaskAsync(Guid.NewGuid(), CancellationToken.None, backgroundPriority: false))
            .WaitAsync(TimeSpan.FromSeconds(60));
        var preview = await OnUi(() => rig.Runner.PreviewCustomTaskAsync(Guid.NewGuid(), CancellationToken.None))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(CleanupRunOutcome.ProfileNotFound, report.Outcome);
        Assert.Equal(CleanupRunOutcome.ProfileNotFound, preview.Outcome);
        Assert.Single(Directory.GetFiles(source));
        Assert.False(File.Exists(rig.HistoryPath));
        Assert.False(CleanupRunGate.IsHeld);
    }

    [Fact]
    public async Task RunCustomTaskAsync_returns_Busy_while_a_cleanup_runs()
    {
        var rig = CreateRig();
        var (task, source) = SaveCustomTask(rig, "Busy", files: 1);

        using (var lease = CleanupRunGate.TryEnter("test-holder"))
        {
            Assert.NotNull(lease);
            var report = await OnUi(() => rig.Runner.RunCustomTaskAsync(task.Id, CancellationToken.None, backgroundPriority: false))
                .WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(CleanupRunOutcome.Busy, report.Outcome);
        }

        Assert.Single(Directory.GetFiles(source));
        Assert.False(File.Exists(rig.HistoryPath));
    }

    [Fact]
    public async Task PreviewCustomTaskAsync_measures_without_deleting_or_recording()
    {
        var rig = CreateRig();
        var (task, source) = SaveCustomTask(rig, "Preview", files: 3);

        var preview = await OnUi(() => rig.Runner.PreviewCustomTaskAsync(task.Id, CancellationToken.None))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(CleanupRunOutcome.Completed, preview.Outcome);
        Assert.Equal(3, preview.Files);
        Assert.Equal(TestSizes.AllocatedUnder(source), preview.Bytes);
        Assert.Equal(3, Directory.GetFiles(source).Length);
        Assert.False(File.Exists(rig.HistoryPath));
    }

    [Fact]
    public async Task PreviewCustomTaskAsync_of_a_RunElevated_task_on_an_admin_only_folder_is_measured_on_the_run()
    {
        var rig = CreateRig();
        var (task, source) = SaveCustomTask(rig, "Admin preview", files: 2, runElevated: true);

        using var deny = DenyListing(source);
        var preview = await OnUi(() => rig.Runner.PreviewCustomTaskAsync(task.Id, CancellationToken.None))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Null(preview.RefusedReasonKey);
        Assert.Equal(CleanupRunOutcome.Completed, preview.Outcome);
        Assert.True(preview.MeasuredOnRun);
        Assert.Equal(0, preview.Files);
    }

    [Fact]
    public async Task PreviewCustomTaskAsync_of_an_unelevated_task_on_an_admin_only_folder_stays_refused()
    {
        var rig = CreateRig();
        var (task, source) = SaveCustomTask(rig, "User preview", files: 2);

        using var deny = DenyListing(source);
        var preview = await OnUi(() => rig.Runner.PreviewCustomTaskAsync(task.Id, CancellationToken.None))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal("CustomTaskPathNeedsAdmin", preview.RefusedReasonKey);
        Assert.False(preview.MeasuredOnRun);
    }

    /// <summary>Denies the current user listing the folder and removing its children; disposing restores access.</summary>
    private static IDisposable DenyListing(string folder)
    {
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var rule = new System.Security.AccessControl.FileSystemAccessRule(
            user,
            System.Security.AccessControl.FileSystemRights.ListDirectory
                | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles,
            System.Security.AccessControl.AccessControlType.Deny);
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);
        return new DenyScope(folder, rule);
    }

    private sealed class DenyScope(string folder, System.Security.AccessControl.FileSystemAccessRule rule) : IDisposable
    {
        public void Dispose()
        {
            var info = new DirectoryInfo(folder);
            var security = info.GetAccessControl();
            security.RemoveAccessRule(rule);
            info.SetAccessControl(security);
        }
    }

    [Fact]
    public async Task A_RunElevated_task_goes_to_the_elevated_host()
    {
        var rig = CreateRig();
        var (task, source) = SaveCustomTask(rig, "Admin task", files: 2, runElevated: true);
        var helper = new HelperStandIn();
        _cleanup.Add(helper);
        rig.Dedicated = () =>
        {
            var fresh = new ElevatedHost(rig.Logging);
            helper.AttachTo(fresh);
            fresh.EnsureStartedOverrideForTest = _ =>
            {
                rig.CountStartRequest();
                return Task.FromResult(true);
            };
            return fresh;
        };

        var report = await OnUi(() => rig.Runner.RunCustomTaskAsync(task.Id, CancellationToken.None, backgroundPriority: false))
            .WaitAsync(TimeSpan.FromSeconds(60));

        // Nothing ran in this process: the stand-in answered and both files are still here.
        Assert.Equal(2, Directory.GetFiles(source).Length);
        Assert.Contains("cleanup-custom-task", helper.Commands);
        var payload = Assert.Single(helper.CustomTaskPayloads);
        Assert.Contains("\"runElevated\":true", payload);
        Assert.Contains("\"sourceFolder\":", payload);
        Assert.Equal(CleanupRunOutcome.CompletedWithSkips, report.Outcome);
        Assert.Equal(3, report.Files);
        Assert.Equal(4096, report.Bytes);
        Assert.Equal(1, report.SkippedFiles);
        var entry = Assert.Single(new CleanupHistoryService(rig.Logging, rig.HistoryPath).Load());
        Assert.Equal("task:" + task.Id, entry.Origin);
        Assert.Equal(4096, entry.FreedBytes);
    }

    [Fact]
    public async Task A_RunElevated_task_never_reuses_a_helper_that_is_already_running()
    {
        var rig = CreateRig();
        var (task, _) = SaveCustomTask(rig, "Admin task", files: 2, runElevated: true);
        var running = new HelperStandIn();
        _cleanup.Add(running);
        running.AttachTo(rig.Host);
        rig.Host.EnsureStartedOverrideForTest = _ => Task.FromResult(true);
        var own = new HelperStandIn();
        _cleanup.Add(own);
        rig.Dedicated = () =>
        {
            var fresh = new ElevatedHost(rig.Logging);
            own.AttachTo(fresh);
            fresh.EnsureStartedOverrideForTest = _ =>
            {
                rig.CountStartRequest();
                return Task.FromResult(true);
            };
            return fresh;
        };

        await OnUi(() => rig.Runner.RunCustomTaskAsync(task.Id, CancellationToken.None, backgroundPriority: false))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Empty(running.Commands);
        Assert.Contains("cleanup-custom-task", own.Commands);
        Assert.Equal(1, rig.StartRequests);
    }

    [Fact]
    public async Task A_RunElevated_task_whose_prompt_is_turned_down_touches_nothing()
    {
        var rig = CreateRig();
        var (task, source) = SaveCustomTask(rig, "Admin task", files: 2, runElevated: true);

        var report = await OnUi(() => rig.Runner.RunCustomTaskAsync(task.Id, CancellationToken.None, backgroundPriority: false))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(CleanupRunOutcome.Stopped, report.Outcome);
        Assert.Equal("CustomTaskAdminDeclined", report.RefusedReasonKey);
        Assert.Equal(1, rig.StartRequests);
        Assert.Equal(2, Directory.GetFiles(source).Length);
        Assert.False(File.Exists(rig.HistoryPath));
        Assert.False(CleanupRunGate.IsHeld);
    }

    [Theory]
    [InlineData(CleanupElevationPolicy.Never)]
    [InlineData(CleanupElevationPolicy.OnlyIfHelperRunning)]
    [InlineData(CleanupElevationPolicy.ServiceOnly)]
    public async Task A_RunElevated_task_without_a_prompt_or_a_service_route_never_starts_a_helper(CleanupElevationPolicy policy)
    {
        var rig = CreateRig();
        var (task, source) = SaveCustomTask(rig, "Admin task", files: 2, runElevated: true);

        var report = await OnUi(() => rig.Runner.RunCustomTaskAsync(task.Id, CancellationToken.None, true, policy))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal("CustomTaskAdminDeclined", report.RefusedReasonKey);
        Assert.Equal(0, rig.StartRequests);
        Assert.Equal(2, Directory.GetFiles(source).Length);
    }

    [Fact]
    public async Task A_RunElevated_task_with_the_service_route_starts_its_own_helper()
    {
        var rig = CreateRig();
        var (task, _) = SaveCustomTask(rig, "Admin task", files: 2, runElevated: true);
        var helper = new HelperStandIn();
        _cleanup.Add(helper);
        rig.Dedicated = () =>
        {
            var fresh = new ElevatedHost(rig.Logging) { ServiceRoute = (_, _) => Task.FromResult<int?>(null) };
            helper.AttachTo(fresh);
            fresh.EnsureStartedOverrideForTest = _ =>
            {
                rig.CountStartRequest();
                return Task.FromResult(true);
            };
            return fresh;
        };

        await OnUi(() => rig.Runner.RunCustomTaskAsync(task.Id, CancellationToken.None, true, CleanupElevationPolicy.ServiceOnly))
            .WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Contains("cleanup-custom-task", helper.Commands);
        Assert.Equal(1, rig.StartRequests);
    }

    /// <summary>A saved delete-everything task over a fresh temp folder holding <paramref name="files"/> files of 10 bytes.</summary>
    private (CustomCleanupTask Task, string Source) SaveCustomTask(Rig rig, string name, int files, bool runElevated = false)
    {
        var source = TestTempRun.Create("wu-custom-task-");
        for (var i = 0; i < files; i++)
            File.WriteAllBytes(Path.Combine(source, $"file{i}.tmp"), new byte[10]);

        var task = new CustomCleanupTask
        {
            Name = name,
            SourceFolder = source,
            Action = CustomTaskAction.Delete,
            Filter = CustomTaskFilterKind.All,
            RunElevated = runElevated,
        };
        Assert.Null(rig.Tasks.Save(task));
        return (task, source);
    }

    [Fact]
    public async Task A_call_off_the_UI_thread_is_refused()
    {
        var rig = CreateRig();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.Run(() => rig.Runner.RunAsync(Request(ids: [SafeA]), CancellationToken.None)));
    }
}
