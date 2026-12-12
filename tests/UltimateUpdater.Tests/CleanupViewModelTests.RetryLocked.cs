using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    /// <summary>A service whose pass leaves one file in use and whose second attempt reports a fixed result.</summary>
    private sealed class LockedFileService(LoggingService logging, CleanupRetryResult retry) : CleanupService(logging)
    {
        public int Retries { get; private set; }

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
            IReadOnlyCollection<string>? confirmedEntryPaths = null) =>
            Task.FromResult(new CleanupOutcome(500, 2, 1, SkippedBytes: 100, InUsePaths: [@"C:\wu-locked\busy.tmp"]));

        public override Task<CleanupRetryResult> RetryInUseAsync(
            CleanupTarget target, IReadOnlyList<string> paths, CancellationToken cancellationToken,
            IReadOnlyCollection<string>? excludedEntryPaths = null, bool recycleInsteadOfDelete = false, PauseGate? pause = null)
        {
            Retries++;
            return Task.FromResult(retry);
        }
    }

    private async Task<(CleanupViewModel ViewModel, LockedFileService Service, string? Status)> RunLockedAsync(CleanupRetryResult retry)
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;
        var logging = new LoggingService();
        var service = new LockedFileService(logging, retry);
        var viewModel = new CleanupViewModel(
            service, logging, CreateSettings(), history: CreateHistory(),
            catalogBuilder: _ => [FolderTarget("locked", Path.Combine(Path.GetTempPath(), "wu-locked-one"))]);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        viewModel.Items[0].IsSelected = true;

        string? status = null;
        var previousDelay = CleanupService.RetryDelay;
        CleanupService.RetryDelay = TimeSpan.Zero;
        CleanupService.BeforeRetryForTest.Value = () => status = viewModel.CurrentItemText;
        try
        {
            await viewModel.RunCleanupAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            CleanupService.BeforeRetryForTest.Value = null;
            CleanupService.RetryDelay = previousDelay;
        }

        return (viewModel, service, status);
    }

    [Fact]
    public async Task A_file_freed_by_the_retry_moves_from_skipped_to_freed()
    {
        var (viewModel, service, status) = await RunLockedAsync(new CleanupRetryResult(100, 1, 1, 100));

        Assert.True(viewModel.IsFinished);
        Assert.Equal(1, service.Retries);
        Assert.Equal(600, viewModel.FreedBytes);
        Assert.Equal(0, viewModel.SkippedFiles);
        Assert.Equal(0, viewModel.SkippedBytes);
        Assert.Equal(LocalizationService.Instance["CleanupRetryingLocked"], status);
    }

    [Fact]
    public async Task A_file_the_retry_could_not_free_stays_skipped()
    {
        var (viewModel, service, _) = await RunLockedAsync(default);

        Assert.True(viewModel.IsFinished);
        Assert.Equal(1, service.Retries);
        Assert.Equal(500, viewModel.FreedBytes);
        Assert.Equal(1, viewModel.SkippedFiles);
        Assert.Equal(100, viewModel.SkippedBytes);
    }
}
