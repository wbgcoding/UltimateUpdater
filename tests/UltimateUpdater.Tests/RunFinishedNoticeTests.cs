using System.Net.Http;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.SelfUpdate;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>
/// A run that ends while nobody can see the window says so with one balloon; with the window up it stays quiet.
/// <see cref="MainViewModel.MainWindowVisibleOverride"/> stands in for the window, as in the restart dialog tests.
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public sealed class RunFinishedNoticeTests
{
    private static (MainViewModel ViewModel, List<(string Title, string Message)> Raised) Create()
    {
        var logging = new LoggingService();
        var dir = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "wu-runfinished-" + Guid.NewGuid().ToString("N"))).FullName;
        var settings = new SettingsService(logging, Path.Combine(dir, "settings.json"));
        settings.Current.Ui.Language = "en";
        var notifications = new NotificationService(settings, logging, new AutomationStateStore(logging, Path.Combine(dir, "state.json")))
        {
            RaiseWithoutApplicationForTest = true,
        };

        var raised = new List<(string, string)>();
        notifications.NotificationRequested += (title, message) => raised.Add((title, message));

        var sources = MockUpdateSource.CreateAll();
        var history = new HistoryService(logging);
        var viewModel = new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
            new IconCacheService(logging), new InstallQueue(sources, settings, history, logging), history,
            new AutostartService(logging), notifications,
            new SelfUpdateService(new HttpClient(), logging, new PublicUpdateChannel(logging)), sources);
        return (viewModel, raised);
    }

    private static UpdateRowViewModel Row(string id, bool succeeded)
    {
        var row = new UpdateRowViewModel(new UpdateItem
        {
            Id = id, SourceId = "winget", Category = UpdateCategory.Software, Name = id,
            InstalledVersion = "1.0", AvailableVersion = "2.0",
        });
        row.BeginInstall();
        row.ApplyInstallStatus(succeeded
            ? new InstallItemStatus("winget", id, 100, "done", true, null)
            : new InstallItemStatus("winget", id, 0, "failed", false, "failed"));
        return row;
    }

    [Fact]
    public void Hidden_window_gets_the_notice()
    {
        WpfHarness.OnUiThread(() =>
        {
            QuietMode.OverrideForTest = () => false;
            try
            {
                var (viewModel, raised) = Create();
                viewModel.MainWindowVisibleOverride = () => false;

                viewModel.ReportRunFinished([Row("a", true), Row("b", true), Row("c", false)]);

                var notice = Assert.Single(raised);
                Assert.Equal(LocalizationService.Instance["NotifyRunFinishedTitle"], notice.Title);
                Assert.Equal(string.Format(LocalizationService.Instance["NotifyRunFinishedBody"], 2, 1), notice.Message);
            }
            finally
            {
                QuietMode.OverrideForTest = null;
            }
        });
    }

    [Fact]
    public void Visible_window_gets_none()
    {
        WpfHarness.OnUiThread(() =>
        {
            QuietMode.OverrideForTest = () => false;
            try
            {
                var (viewModel, raised) = Create();
                viewModel.MainWindowVisibleOverride = () => true;

                viewModel.ReportRunFinished([Row("a", true), Row("b", false)]);

                Assert.Empty(raised);
            }
            finally
            {
                QuietMode.OverrideForTest = null;
            }
        });
    }

    [Fact]
    public void A_run_that_finished_no_row_says_nothing()
    {
        WpfHarness.OnUiThread(() =>
        {
            QuietMode.OverrideForTest = () => false;
            try
            {
                var (viewModel, raised) = Create();
                viewModel.MainWindowVisibleOverride = () => false;

                viewModel.ReportRunFinished([]);

                Assert.Empty(raised);
            }
            finally
            {
                QuietMode.OverrideForTest = null;
            }
        });
    }
}
