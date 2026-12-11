using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private const long OneGib = 1024L * 1024 * 1024;

    /// <summary>A service whose clean pass changes the (faked) free space and reports a fixed freed figure.</summary>
    private sealed class GainCleanupService(LoggingService logging, Action onClean, long freed) : CleanupService(logging)
    {
        public override Task<CleanupScanResult> ScanAsync(
            CleanupTarget target, CancellationToken cancellationToken, int recycleBinMinAgeDays = 0) =>
            Task.FromResult(new CleanupScanResult(0, 0, 0));

        public override Task<CleanupOutcome> CleanAsync(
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
            onClean();
            return Task.FromResult(new CleanupOutcome(freed, 1, 0));
        }
    }

    /// <summary>One run over a fabricated folder row, with the system drive going from <paramref name="before"/> to <paramref name="after"/> free bytes while it cleans.</summary>
    private async Task<CleanupViewModel> RunWithFreeSpaceAsync(long before, long after, long freed)
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;
        var current = before;
        var logging = new LoggingService();
        var viewModel = new CleanupViewModel(
            new GainCleanupService(logging, () => current = after, freed), logging, CreateSettings(), history: CreateHistory(),
            catalogBuilder: _ => [FolderTarget("gain", Path.Combine(Path.GetTempPath(), "wu-gain-one"))]);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        viewModel.IsLocalFixedReader = _ => true;
        viewModel.FreeBytesReader = _ => current;
        viewModel.RefreshDriveFree();
        viewModel.Items[0].IsSelected = true;

        await viewModel.RunCleanupAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return viewModel;
    }

    [Fact]
    public async Task Real_gain_uses_free_space_before_and_after()
    {
        var viewModel = await RunWithFreeSpaceAsync(10 * OneGib, 11 * OneGib, freed: OneGib);

        Assert.True(viewModel.IsFinished);
        Assert.True(viewModel.HasRealGain);
        var line = Assert.Single(viewModel.RealGainLines);
        Assert.Contains(ByteSize.Format(11 * OneGib), line);
        Assert.Contains("+" + ByteSize.Format(OneGib), line);
        Assert.False(viewModel.ShowsRealGainExplanation);
    }

    [Fact]
    public async Task Real_gain_without_a_gain_names_no_increase()
    {
        var viewModel = await RunWithFreeSpaceAsync(10 * OneGib, 10 * OneGib - 1024, freed: 0);

        var line = Assert.Single(viewModel.RealGainLines);
        Assert.DoesNotContain("+", line);
        Assert.Contains(ByteSize.Format(10 * OneGib - 1024), line);
    }

    [Fact]
    public async Task The_history_entry_keeps_the_system_drive_before_and_after()
    {
        var logging = new LoggingService();
        var current = 5 * OneGib;
        var history = CreateHistory();
        var viewModel = new CleanupViewModel(
            new GainCleanupService(logging, () => current = 7 * OneGib, 0), logging, CreateSettings(), history: history,
            catalogBuilder: _ => [FolderTarget("gain", Path.Combine(Path.GetTempPath(), "wu-gain-two"))]);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;
        viewModel.IsLocalFixedReader = _ => true;
        viewModel.FreeBytesReader = _ => current;
        viewModel.RefreshDriveFree();
        viewModel.Items[0].IsSelected = true;

        await viewModel.RunCleanupAsync().WaitAsync(TimeSpan.FromSeconds(30));

        var entry = history.Load()[0];
        Assert.Equal(5 * OneGib, entry.FreeBefore);
        Assert.Equal(7 * OneGib, entry.FreeAfter);
    }

    [Theory]
    [InlineData(10 * OneGib, 10 * OneGib, false)]
    [InlineData(10 * OneGib, 10 * OneGib + OneGib / 20, false)]
    [InlineData(10 * OneGib, 12 * OneGib, true)]
    [InlineData(10 * OneGib, 8 * OneGib, true)]
    [InlineData(0, 100 * 1024, false)]
    [InlineData(0, 50 * 1024 * 1024, true)]
    public void Explain_line_shows_only_beyond_ten_percent(long freed, long gained, bool shown) =>
        Assert.Equal(shown, CleanupViewModel.RealGainDiffers(freed, gained));
}
