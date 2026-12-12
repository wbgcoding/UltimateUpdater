using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// A run the user stopped reads as stopped even when its targets swallow the stop (Disk Cleanup answers with
/// a stopped outcome instead of throwing), and a stopped run that freed nothing does not show the success
/// figure. Before, such a run ended as "Cleanup finished" with a green "+0.0 B".
/// </summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupStoppedRunTests
{
    /// <summary>Waits until the stop reaches it, then answers the way a target that swallows the stop does.</summary>
    private sealed class SwallowingService(LoggingService logging) : CleanupService(logging)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task<CleanupScanResult> ScanAsync(
            CleanupTarget target, CancellationToken cancellationToken, int recycleBinMinAgeDays = 0) =>
            Task.FromResult(new CleanupScanResult(0, 0, 0));

        public override async Task<CleanupOutcome> CleanAsync(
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
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            return new CleanupOutcome(0, 0, 0, WasStopped: true);
        }
    }

    private static (CleanupViewModel ViewModel, SwallowingService Service) CreateRun()
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;
        var logging = new LoggingService();
        var service = new SwallowingService(logging);
        var settings = new SettingsService(
            logging, Path.Combine(TestTempRun.Create("wu-stopped-s-"), "settings.json"));
        var history = new CleanupHistoryService(
            logging, Path.Combine(TestTempRun.Create("wu-stopped-h-"), "history.json"));
        var viewModel = new CleanupViewModel(service, logging, settings, history: history);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        viewModel.ComponentStoreResult = new ComponentStoreAnalysis(1_000_000_000, null, null, null);

        var item = viewModel.Items.First(i => i.Target.Kind == CleanupKind.Directories && !i.Target.NeedsElevation);
        foreach (var other in viewModel.Items)
            other.IsSelected = ReferenceEquals(other, item);

        return (viewModel, service);
    }

    [Fact]
    public async Task A_stop_that_the_target_swallows_still_ends_the_run_as_stopped()
    {
        var (viewModel, service) = CreateRun();
        await viewModel.StartScanAsync().WaitAsync(TimeSpan.FromSeconds(30));

        var run = viewModel.RunCleanupAsync();
        await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));

        viewModel.StopCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(viewModel.WasStopped);
        Assert.Equal(CleanupStatusKind.Stopped, viewModel.StatusKind);
        Assert.True(viewModel.FinishedFigureIsNeutral);
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(true, 1_500, false)]
    [InlineData(false, 0, false)]
    [InlineData(false, 1_500, false)]
    public void Only_a_stopped_run_that_freed_nothing_has_a_neutral_figure(bool stopped, long freed, bool neutral)
    {
        var logging = new LoggingService();
        var settings = new SettingsService(
            logging, Path.Combine(TestTempRun.Create("wu-stopped-n-"), "settings.json"));
        var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);

        viewModel.FreedBytes = freed;
        viewModel.WasStopped = stopped;

        Assert.Equal(neutral, viewModel.FinishedFigureIsNeutral);
    }
}
