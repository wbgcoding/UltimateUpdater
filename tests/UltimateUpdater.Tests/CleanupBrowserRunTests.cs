using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A browser row whose browser is open is skipped with a sentence naming the browser, never run.</summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupBrowserRunTests
{
    private sealed class OpenBrowserService(LoggingService logging) : CleanupService(logging)
    {
        public override Task<CleanupScanResult> ScanAsync(
            CleanupTarget target, CancellationToken cancellationToken, int recycleBinMinAgeDays = 0) =>
            Task.FromResult(new CleanupScanResult(0, 0, 0));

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
            IReadOnlyCollection<string>? confirmedEntryPaths = null) =>
            Task.FromResult(new CleanupOutcome(0, 0, 0, BrowserRunning: true));
    }

    [Fact]
    public async Task A_row_of_an_open_browser_is_skipped_and_names_the_browser()
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;
        CleanupCatalog.BrowsersForTest.Value =
        [
            new InstalledBrowser("edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"],
                [new BrowserProfile("Default", @"C:\fake\Default", @"C:\fake\Default")]),
        ];
        try
        {
            var logging = new LoggingService();
            var settings = new SettingsService(
                logging, Path.Combine(TestTempRun.Create("wu-browser-run-s-"), "settings.json"));
            var history = new CleanupHistoryService(
                logging, Path.Combine(TestTempRun.Create("wu-browser-run-h-"), "history.json"));
            var viewModel = new CleanupViewModel(new OpenBrowserService(logging), logging, settings, history: history);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            var item = viewModel.Items.Single(i => i.Target.Id == "browser:edge:cookies");
            foreach (var other in viewModel.Items)
                other.IsSelected = ReferenceEquals(other, item);

            await viewModel.StartScanAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await viewModel.RunCleanupAsync().WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(CleanupTargetState.Skipped, item.RunState);
            Assert.Equal(new CleanupSkipReason("CleanupBrowserRunning", "Microsoft Edge"), item.SkipReason);
            Assert.Contains("Microsoft Edge", item.SkipReason!.Text);
            Assert.False(item.IsDone);
            Assert.Equal(0, item.FreedBytes);
        }
        finally
        {
            CleanupCatalog.BrowsersForTest.Value = null;
        }
    }
}
