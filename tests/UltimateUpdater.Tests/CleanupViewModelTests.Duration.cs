using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    /// <summary>A service whose clean takes a moment, so the run has a measurable length.</summary>
    private sealed class SlowService(LoggingService logging) : CleanupService(logging)
    {
        public override Task<CleanupScanResult> ScanAsync(
            CleanupTarget target, CancellationToken cancellationToken, int recycleBinMinAgeDays = 0) =>
            Task.FromResult(new CleanupScanResult(0, 0, 0));

        public override async Task<CleanupOutcome> CleanAsync(
            CleanupTarget target, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken,
            PauseGate? pause = null, RegistryCleanupSettings? registrySettings = null,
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
            await Task.Delay(60, cancellationToken);
            return new CleanupOutcome(10, 1, 0);
        }
    }

    [Fact]
    public async Task A_finished_area_records_how_long_it_took()
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;
        var logging = new LoggingService();
        var history = CreateHistory();
        var viewModel = new CleanupViewModel(
            new SlowService(logging), logging, CreateSettings(), history: history,
            catalogBuilder: _ => [FolderTarget("slow", Path.Combine(Path.GetTempPath(), "wu-slow-one"))]);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        viewModel.Items[0].IsSelected = true;

        await viewModel.RunCleanupAsync().WaitAsync(TimeSpan.FromSeconds(30));

        var area = Assert.Single(Assert.Single(history.Load()).Areas);
        Assert.True(area.DurationMs is > 0, $"duration was {area.DurationMs}");
        Assert.Equal(TimeSpan.FromMilliseconds(area.DurationMs!.Value), viewModel.DurationEstimator.Recorded("slow"));
        Assert.Equal(viewModel.DurationEstimator.Recorded("slow"), viewModel.Items[0].LastRunTook);
    }

    [Fact]
    public void The_header_estimate_follows_the_ticked_rows_and_rows_show_their_last_time()
    {
        ElevationService.IsElevatedForTest.Value = true;
        var history = CreateHistory();
        history.Append(new CleanupHistoryEntry
        {
            Timestamp = DateTimeOffset.UtcNow.AddDays(-1),
            Areas = [new CleanupHistoryArea { Id = "repair", TitleKey = "x", DurationMs = 5 * 60_000 }],
        });
        var viewModel = new CleanupViewModel(
            new CleanupService(new LoggingService()), new LoggingService(), CreateSettings(), history: history,
            catalogBuilder: _ => [RepairTarget("repair"), FolderTarget("temp", Path.Combine(Path.GetTempPath(), "wu-est-one"))]);
        WpfHarness.WaitForCleanupCatalog(viewModel);

        Assert.False(viewModel.ShowsEstimatedDuration);

        Find(viewModel, "temp").IsSelected = true;
        Assert.True(viewModel.ShowsEstimatedDuration);
        Assert.Equal(TimeSpan.FromSeconds(10), viewModel.EstimatedDuration);

        Find(viewModel, "repair").IsSelected = true;
        Assert.Equal(TimeSpan.FromMinutes(5), viewModel.EstimatedDuration);

        var loc = LocalizationService.Instance;
        var expected = string.Format(loc["CleanupEstimatedDuration"], string.Format(loc["CleanupDurationMinutes"], 5));
        Assert.Equal(expected, viewModel.EstimatedDurationText);

        var repairRow = Find(viewModel, "repair");
        Assert.True(repairRow.ShowsLastDuration);
        Assert.Equal(string.Format(loc["CleanupRowDuration"], string.Format(loc["CleanupDurationMinutes"], 5)), repairRow.LastDurationText);
        Assert.False(Find(viewModel, "temp").ShowsLastDuration);
    }

    [Fact]
    public void The_plain_component_cleanup_is_not_counted_when_resetbase_replaces_it()
    {
        ElevationService.IsElevatedForTest.Value = true;
        var viewModel = CreateWithTargets(RepairTarget("component-cleanup"), RepairTarget("component-resetbase"));
        TickAll(viewModel);

        // Same lane, summed: resetbase 15 min; the superseded plain cleanup (10 min) adds nothing.
        Assert.Equal(TimeSpan.FromMinutes(15), viewModel.EstimatedDuration);
    }
}
