using System.Net.Http;
using System.Windows.Shell;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.SelfUpdate;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>
/// The main window's taskbar button: fills with the batch, moves while scanning, goes red after a failed run until the window is looked at.
/// <see cref="MainViewModel.MainWindowActiveOverride"/> stands in for the window.
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public sealed class TaskbarProgressTests
{
    private static MainViewModel Create()
    {
        var logging = new LoggingService();
        var dir = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "wu-taskbar-" + Guid.NewGuid().ToString("N"))).FullName;
        var settings = new SettingsService(logging, Path.Combine(dir, "settings.json"));
        settings.Current.Ui.Language = "en";
        var notifications = new NotificationService(settings, logging, new AutomationStateStore(logging, Path.Combine(dir, "state.json")))
        {
            RaiseWithoutApplicationForTest = true,
        };

        var sources = MockUpdateSource.CreateAll();
        var history = new HistoryService(logging);
        return new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
            new IconCacheService(logging), new InstallQueue(sources, settings, history, logging), history,
            new AutostartService(logging), notifications,
            new SelfUpdateService(new HttpClient(), logging, new PublicUpdateChannel(logging)), sources);
    }

    private static UpdateRowViewModel Row(string id, bool? succeeded)
    {
        var row = new UpdateRowViewModel(new UpdateItem
        {
            Id = id, SourceId = "winget", Category = UpdateCategory.Software, Name = id,
            InstalledVersion = "1.0", AvailableVersion = "2.0",
        });
        row.BeginInstall();
        if (succeeded is { } ok)
        {
            row.ApplyInstallStatus(ok
                ? new InstallItemStatus("winget", id, 100, "done", true, null)
                : new InstallItemStatus("winget", id, 0, "failed", false, "failed"));
        }

        return row;
    }

    [Fact]
    public void Taskbar_state_follows_install_progress()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);

            viewModel.InstallBatch.Add(Row("a", true));
            viewModel.InstallBatch.Add(Row("b", null));
            viewModel.InstallBatch.Add(Row("c", null));
            viewModel.InstallBatch.Add(Row("d", null));
            viewModel.IsInstalling = true;

            Assert.Equal(TaskbarItemProgressState.Normal, viewModel.TaskbarState);
            Assert.Equal(0.25, viewModel.TaskbarValue, 3);

            var changed = new List<string?>();
            viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            viewModel.IsInstalling = false;

            Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);
            Assert.Contains(nameof(MainViewModel.TaskbarState), changed);

            viewModel.IsScanning = true;
            Assert.Equal(TaskbarItemProgressState.Indeterminate, viewModel.TaskbarState);
            viewModel.IsScanning = false;
            Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);
        });
    }

    [Fact]
    public void Failure_turns_the_bar_red_until_activated()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.MainWindowActiveOverride = () => false;
            var flashes = 0;
            viewModel.TaskbarFlashRequested += () => flashes++;

            var batch = new List<UpdateRowViewModel> { Row("a", true), Row("b", false) };
            viewModel.NoteTaskbarRunEnd(batch);

            Assert.Equal(TaskbarItemProgressState.Error, viewModel.TaskbarState);
            Assert.Equal(1.0, viewModel.TaskbarValue);
            Assert.Equal(1, flashes);

            viewModel.AcknowledgeTaskbarFailure();
            Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);

            // The next run starts the bar over, even if the last one was never looked at.
            viewModel.NoteTaskbarRunEnd(batch);
            Assert.Equal(TaskbarItemProgressState.Error, viewModel.TaskbarState);
            viewModel.IsInstalling = true;
            viewModel.InstallBatch.Add(Row("x", null));
            Assert.Equal(TaskbarItemProgressState.Normal, viewModel.TaskbarState);
            viewModel.IsInstalling = false;
            Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);
        });
    }

    [Fact]
    public void A_run_that_ends_in_front_of_the_user_stays_quiet()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.MainWindowActiveOverride = () => true;
            var flashes = 0;
            viewModel.TaskbarFlashRequested += () => flashes++;

            viewModel.NoteTaskbarRunEnd([Row("a", false)]);

            Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);
            Assert.Equal(0, flashes);
        });
    }
}
