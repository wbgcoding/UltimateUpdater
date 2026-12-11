using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A finished cleanup says what it freed once, as an important announcement a screen reader never drops.</summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupAnnouncementTests
{
    private const long Freed = 3L * 1024 * 1024;

    private sealed class FreeingService(LoggingService logging) : CleanupService(logging)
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
            Task.FromResult(new CleanupOutcome(Freed, 1, 0));
    }

    [Fact]
    public async Task Cleanup_end_raises_one_important_announcement()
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
                logging, Path.Combine(TestTempRun.Create("wu-announce-clean-s-"), "settings.json"));
            var history = new CleanupHistoryService(
                logging, Path.Combine(TestTempRun.Create("wu-announce-clean-h-"), "history.json"));
            var viewModel = new CleanupViewModel(new FreeingService(logging), logging, settings, history: history);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            var item = viewModel.Items.Single(i => i.Target.Id == "browser:edge:cookies");
            foreach (var other in viewModel.Items)
                other.IsSelected = ReferenceEquals(other, item);

            var heard = new List<(string Text, bool Important)>();
            viewModel.Announcement += (text, important) => heard.Add((text, important));

            await viewModel.StartScanAsync().WaitAsync(TimeSpan.FromSeconds(30));
            await viewModel.RunCleanupAsync().WaitAsync(TimeSpan.FromSeconds(30));

            var important = Assert.Single(heard, h => h.Important);
            Assert.Equal(string.Format(LocalizationService.Instance["AnnounceCleanupFinished"], ByteSize.Format(viewModel.FreedBytes)), important.Text);
            Assert.True(viewModel.FreedBytes > 0);
            Assert.Equal(important, heard[^1]);
        }
        finally
        {
            CleanupCatalog.BrowsersForTest.Value = null;
        }
    }
}
