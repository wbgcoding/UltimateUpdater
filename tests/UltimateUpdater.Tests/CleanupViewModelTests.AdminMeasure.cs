using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

// Opening the window never raises the admin prompt: rows that need the rights wait for a click or for Clean.
public partial class CleanupViewModelTests
{
    private const long FakeMeasuredBytes = 4096;

    /// <summary>A helper stand-in: answers a "scan" job with one measurement per target and every other job with "done", and remembers what it was asked in order.</summary>
    private sealed class AdminScanWorker : IDisposable
    {
        private readonly AnonymousPipeServerStream _workerToApp = new(PipeDirection.In);
        private readonly AnonymousPipeServerStream _appToWorker = new(PipeDirection.Out);
        private readonly StreamWriter _replies;
        private readonly StreamReader _commands;

        public ConcurrentQueue<string> Jobs { get; } = new();

        /// <summary>True: a "scan" job is taken but never answered, like a helper that is busy for ever.</summary>
        public volatile bool HoldScans;

        public AdminScanWorker()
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
                    {
                        // A cancelled job ends with "done", as the real worker does.
                        var control = root.GetProperty("payload");
                        if (control.GetProperty("action").GetString() == "cancel")
                            _replies.WriteLine($"{{\"id\":\"{control.GetProperty("jobId").GetString()}\",\"payload\":{{\"type\":\"done\"}}}}");

                        continue;
                    }

                    var id = root.GetProperty("id").GetString()!;
                    var payload = root.GetProperty("payload");
                    var command = payload.GetProperty("command").GetString();
                    var ids = payload.GetProperty("targetIds").EnumerateArray().Select(e => e.GetString()!).ToList();
                    Jobs.Enqueue($"{command}:{string.Join(",", ids)}");

                    if (command == "scan" && HoldScans)
                        continue;

                    if (command == "scan")
                    {
                        foreach (var targetId in ids)
                        {
                            _replies.WriteLine(
                                $"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"scan\",\"id\":\"{targetId}\",\"bytes\":{FakeMeasuredBytes},\"files\":2}}}}");
                        }
                    }

                    if (command == "clean")
                        _replies.WriteLine($"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"result\",\"freed\":0,\"files\":0}}}}");

                    _replies.WriteLine($"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"done\"}}}}");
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

    private sealed class AdminRig : IDisposable
    {
        public required CleanupViewModel ViewModel { get; init; }

        public required ElevatedHost Host { get; init; }

        public required AdminScanWorker Worker { get; init; }

        /// <summary>How often the consent dialog was shown.</summary>
        public int Prompts;

        /// <summary>How often the app asked the host to start the helper.</summary>
        public int StartRequests;

        public void Dispose() => Worker.Dispose();
    }

    /// <summary>A window over the real catalogue with a helper stand-in. With <paramref name="helperRunning"/> false the helper starts (attaches) only when asked to, after the consent dialog said yes.</summary>
    private static AdminRig CreateAdminRig(bool helperRunning)
    {
        // An elevated test runner would skip every elevation path and prove nothing.
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;

        var logging = new LoggingService();
        var host = new ElevatedHost(logging);
        var worker = new AdminScanWorker();
        var settings = CreateSettings();
        settings.Current.Install.CreateRestorePoint = false;
        CleanupViewModel? viewModel = null;
        OnUi(() =>
        {
            viewModel = new CleanupViewModel(new InertCleanupService(logging), logging, settings, elevated: host);
            WpfHarness.WaitForCleanupCatalog(viewModel);
        });

        var rig = new AdminRig { ViewModel = viewModel!, Host = host, Worker = worker };
        host.EnsureStartedOverrideForTest = _ =>
        {
            Interlocked.Increment(ref rig.StartRequests);
            if (!host.IsRunning)
                worker.AttachTo(host);

            return Task.FromResult(true);
        };
        viewModel.AdminConfirmOverride = (_, _) =>
        {
            Interlocked.Increment(ref rig.Prompts);
            return true;
        };

        if (helperRunning)
            worker.AttachTo(host);

        return rig;
    }

    /// <summary>Waits for a step of a rig test; a timeout names the jobs the helper stand-in saw, so a stuck step explains itself.</summary>
    private static async Task Within(AdminRig rig, Func<Task> start)
    {
        // The window's dispatcher is the UI thread of the harness: helper replies are marshalled onto it.
        Task? step = null;
        OnUi(() => step = start());
        try
        {
            await step!.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("Jobs seen: " + string.Join(" | ", rig.Worker.Jobs));
        }
    }

    private static void OnUi(Action action) => WpfHarness.OnUiThread(action);

    private static List<CleanupItemViewModel> AdminRows(CleanupViewModel viewModel) =>
        viewModel.Items.Where(i => i.Target.NeedsElevation).ToList();

    [Fact]
    public async Task Opening_never_asks_for_admin()
    {
        using var rig = CreateAdminRig(helperRunning: false);

        await Within(rig, () => rig.ViewModel.StartOpenScanAsync());

        Assert.Equal(0, rig.Prompts);
        Assert.Equal(0, rig.StartRequests);
        Assert.False(rig.Host.IsRunning);
    }

    /// <summary>A scan cancelled while the helper works (a run starting, or Cancel) must not wipe the rows the helper had not reached: the run cleans them from what the user confirmed.</summary>
    [Fact]
    public async Task A_cancelled_open_scan_keeps_the_figures_of_admin_rows_the_helper_had_not_reached()
    {
        using var rig = CreateAdminRig(helperRunning: true);
        rig.Worker.HoldScans = true;
        var admin = AdminRows(rig.ViewModel);
        Assert.NotEmpty(admin);
        OnUi(() =>
        {
            foreach (var row in admin)
                row.Bytes = 5_000;
        });

        Task? scan = null;
        OnUi(() => scan = rig.ViewModel.StartOpenScanAsync());
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!rig.Worker.Jobs.Any(j => j.StartsWith("scan:", StringComparison.Ordinal)) && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        OnUi(() => rig.ViewModel.CancelScan());
        await scan!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.All(admin, row =>
        {
            Assert.Equal(5_000, row.Bytes);
            Assert.False(row.IsScanning);
        });
    }

    [Fact]
    public async Task Admin_rows_are_marked_not_measured_without_a_helper()
    {
        using var rig = CreateAdminRig(helperRunning: false);
        LocalizationService.Instance.Apply("en");
        var admin = AdminRows(rig.ViewModel);
        Assert.NotEmpty(admin);
        OnUi(() =>
        {
            foreach (var row in admin)
                row.Bytes = 5_000;
        });

        await Within(rig, () => rig.ViewModel.StartOpenScanAsync());

        Assert.All(admin, row =>
        {
            Assert.True(row.IsAdminUnmeasured);
            Assert.True(row.ShowsAdminUnmeasured);
            Assert.False(row.IsScanning);
            Assert.Equal(0, row.Bytes);
            Assert.False(row.ShowsNothingFound);
            Assert.True(row.HasSizeCell);
            Assert.Equal("Not measured yet", row.NotMeasuredAdminText);
            Assert.Equal("Measure with admin rights", row.MeasureWithAdminText);
        });
        Assert.All(
            rig.ViewModel.Items.Where(i => !i.Target.NeedsElevation),
            row => Assert.False(row.IsAdminUnmeasured));

        // The totals say so while a ticked admin row has no figure, and stop saying so once it is unticked.
        OnUi(() =>
        {
            foreach (var item in rig.ViewModel.Items)
                item.IsSelected = false;
            admin[0].IsSelected = true;
        });
        Assert.True(rig.ViewModel.ShowsTotalsIncomplete);
        OnUi(() => admin[0].IsSelected = false);
        Assert.False(rig.ViewModel.ShowsTotalsIncomplete);
    }

    [Fact]
    public async Task A_running_helper_measures_admin_rows_without_a_prompt()
    {
        using var rig = CreateAdminRig(helperRunning: true);
        var admin = AdminRows(rig.ViewModel);

        await Within(rig, () => rig.ViewModel.StartOpenScanAsync());

        Assert.Equal(0, rig.Prompts);
        Assert.Equal(0, rig.StartRequests);
        Assert.All(admin, row =>
        {
            Assert.False(row.IsAdminUnmeasured);
            Assert.Equal(FakeMeasuredBytes, row.Bytes);
        });
    }

    [Fact]
    public async Task Measure_link_asks_once_and_measures_only_its_rows()
    {
        using var rig = CreateAdminRig(helperRunning: false);
        await Within(rig, () => rig.ViewModel.StartOpenScanAsync());
        var admin = AdminRows(rig.ViewModel);
        Assert.True(admin.Count >= 2);
        Assert.Equal(0, rig.Prompts);

        await Within(rig, () => rig.ViewModel.MeasureWithAdminCommand.ExecuteAsync(admin[0]));

        Assert.Equal(1, rig.Prompts);
        Assert.False(admin[0].IsAdminUnmeasured);
        Assert.Equal(FakeMeasuredBytes, admin[0].Bytes);
        Assert.All(admin.Skip(1), row => Assert.True(row.IsAdminUnmeasured));
        // The started helper also analyses the component store; only the scan jobs say which rows were measured.
        Assert.Equal(
            [$"scan:{admin[0].Target.Id}"],
            rig.Worker.Jobs.Where(j => j.StartsWith("scan:", StringComparison.Ordinal)).ToArray());

        // The helper runs now: the next link needs no question.
        await Within(rig, () => rig.ViewModel.MeasureWithAdminCommand.ExecuteAsync(admin[1]));

        Assert.Equal(1, rig.Prompts);
        Assert.False(admin[1].IsAdminUnmeasured);
    }

    [Fact]
    public async Task A_declined_link_leaves_the_row_unmeasured_and_asks_nothing_more()
    {
        using var rig = CreateAdminRig(helperRunning: false);
        rig.ViewModel.AdminConfirmOverride = (_, _) =>
        {
            Interlocked.Increment(ref rig.Prompts);
            return false;
        };
        await Within(rig, () => rig.ViewModel.StartOpenScanAsync());
        var row = AdminRows(rig.ViewModel)[0];

        await Within(rig, () => rig.ViewModel.MeasureWithAdminCommand.ExecuteAsync(row));

        Assert.Equal(1, rig.Prompts);
        Assert.True(row.IsAdminUnmeasured);
        Assert.Equal(0, rig.StartRequests);
    }

    [Fact]
    public async Task Clean_asks_and_measures_admin_rows_first()
    {
        using var rig = CreateAdminRig(helperRunning: false);
        await Within(rig, () => rig.ViewModel.StartOpenScanAsync());
        var row = AdminRows(rig.ViewModel).First(i => i.Target.Kind == CleanupKind.Directories);
        OnUi(() =>
        {
            foreach (var item in rig.ViewModel.Items)
                item.IsSelected = ReferenceEquals(item, row);
        });

        Assert.True(row.IsAdminUnmeasured);
        Assert.True(rig.ViewModel.CanClean);
        Assert.Equal(0, rig.Prompts);

        await Within(rig, () => rig.ViewModel.RunCleanupAsync());

        Assert.Equal(1, rig.Prompts);
        Assert.False(row.IsAdminUnmeasured);
        var jobs = rig.Worker.Jobs.ToList();
        var scan = jobs.FindIndex(j => j == $"scan:{row.Target.Id}");
        var clean = jobs.FindIndex(j => j.StartsWith("clean:", StringComparison.Ordinal) && j.Contains(row.Target.Id));
        Assert.True(scan >= 0, string.Join(" | ", jobs));
        Assert.True(clean > scan, string.Join(" | ", jobs));
    }
}
