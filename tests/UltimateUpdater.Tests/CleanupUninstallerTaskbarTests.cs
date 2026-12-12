using System.IO;
using System.Windows.Shell;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The taskbar button of the cleanup and uninstaller windows: progress while a run is going, a moving bar while measuring, nothing otherwise; plus the notice a minimised cleanup ends with.</summary>
[Collection("UiLanguage")]
public class CleanupUninstallerTaskbarTests
{
    private static CleanupViewModel NewCleanup()
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-taskbar-"), "settings.json"));
        var history = new CleanupHistoryService(logging, Path.Combine(TestTempRun.Create("wu-taskbar-history-"), "history.json"));
        return new CleanupViewModel(new CleanupService(logging), logging, settings, history: history);
    }

    [Fact]
    public void Cleanup_taskbar_value_follows_percent()
    {
        var viewModel = NewCleanup();
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);
        Assert.Equal(0.0, viewModel.TaskbarValue);

        viewModel.Phase = CleanupPhase.Cleaning;
        viewModel.CleanPercent = 40;
        Assert.Equal(TaskbarItemProgressState.Normal, viewModel.TaskbarState);
        Assert.Equal(0.4, viewModel.TaskbarValue, 3);
        Assert.Contains(nameof(CleanupViewModel.TaskbarValue), changed);

        viewModel.CleanPercent = 100;
        Assert.Equal(1.0, viewModel.TaskbarValue, 3);

        viewModel.Phase = CleanupPhase.Finished;
        Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);
        Assert.Equal(0.0, viewModel.TaskbarValue);
    }

    [Fact]
    public void Cleanup_taskbar_bar_moves_while_measuring()
    {
        var viewModel = NewCleanup();

        viewModel.IsScanning = true;
        Assert.Equal(TaskbarItemProgressState.Indeterminate, viewModel.TaskbarState);

        viewModel.IsScanning = false;
        Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);
    }

    [Fact]
    public void A_minimised_cleanup_that_freed_space_says_so_once_and_a_stopped_or_empty_one_stays_quiet()
    {
        var viewModel = NewCleanup();
        var told = new List<long>();
        viewModel.FinishedNotifier = told.Add;

        viewModel.NoteRunEndedOutOfSight(windowMinimized: false);
        Assert.Empty(told);

        viewModel.NoteRunEndedOutOfSight(windowMinimized: true);
        Assert.Empty(told);

        viewModel.FreedBytes = 3_400_000_000;
        viewModel.NoteRunEndedOutOfSight(windowMinimized: true);
        Assert.Equal([3_400_000_000L], told);

        viewModel.WasStopped = true;
        viewModel.NoteRunEndedOutOfSight(windowMinimized: true);
        Assert.Single(told);
    }

    [Fact]
    public async Task Uninstaller_taskbar_value_follows_done_count()
    {
        var (viewModel, _) = await UninstallerViewModelTests.LoadedAsync(
            UninstallerViewModelTests.Listing("A"), UninstallerViewModelTests.Listing("B"),
            UninstallerViewModelTests.Listing("C"), UninstallerViewModelTests.Listing("D"));
        var rows = viewModel.AllRows.ToList();
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);

        viewModel.Progress = new UninstallProgressViewModel(viewModel, rows);
        viewModel.IsRunning = true;
        Assert.Equal(TaskbarItemProgressState.Normal, viewModel.TaskbarState);
        Assert.Equal(0.0, viewModel.TaskbarValue);

        rows[0].State = UninstallRowState.Removed;
        Assert.Equal(0.25, viewModel.TaskbarValue, 3);
        Assert.Contains(nameof(UninstallerViewModel.TaskbarValue), changed);

        rows[1].State = UninstallRowState.Failed;
        Assert.Equal(0.5, viewModel.TaskbarValue, 3);

        var flashes = 0;
        viewModel.TaskbarFlashRequested += () => flashes++;
        viewModel.IsRunning = false;
        Assert.Equal(TaskbarItemProgressState.None, viewModel.TaskbarState);
        Assert.Equal(1, flashes);
    }
}
