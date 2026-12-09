using System.Windows.Shell;

namespace UltimateUpdater.ViewModels.Main;

// What the main window's taskbar button shows: install progress, a moving bar while scanning, red after a failed run.
public partial class MainViewModel
{
    /// <summary>Set when a run ended with a failed row while the window was not in front; cleared when the window is activated or the next run starts.</summary>
    private bool _taskbarFailed;

    /// <summary>Test seam for whether the main window is the active window. Null in production: the real window is asked.</summary>
    internal Func<bool>? MainWindowActiveOverride { get; set; }

    private bool IsMainWindowActive() =>
        (MainWindowActiveOverride ?? (() => Application.Current?.MainWindow?.IsActive == true))();

    /// <summary>Installing: <see cref="TaskbarItemProgressState.Normal"/>, <see cref="TaskbarItemProgressState.Paused"/> (yellow) while the queue is held. Scanning: indeterminate (a scan has no known total). After a failed run: <see cref="TaskbarItemProgressState.Error"/>, red and full, until the window is activated. Otherwise none.</summary>
    public TaskbarItemProgressState TaskbarState =>
        IsInstalling && InstallTotalCount > 0 ? (IsQueuePaused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal)
        : IsScanning ? TaskbarItemProgressState.Indeterminate
        : _taskbarFailed ? TaskbarItemProgressState.Error
        : TaskbarItemProgressState.None;

    /// <summary>0 to 1: finished rows of the batch while installing, full while the bar is red.</summary>
    public double TaskbarValue =>
        IsInstalling && InstallTotalCount > 0 ? (double)InstallDoneCount / InstallTotalCount
        : _taskbarFailed && !IsScanning ? 1.0
        : 0.0;

    private void RefreshTaskbar()
    {
        OnPropertyChanged(nameof(TaskbarState));
        OnPropertyChanged(nameof(TaskbarValue));
    }

    /// <summary>Called once as a run ends with the final counts: a failure turns the bar red unless the user is already looking at the window, and a run that ended out of sight asks the window to flash its button.</summary>
    internal void NoteTaskbarRunEnd(IReadOnlyCollection<UpdateRowViewModel> batch)
    {
        var failed = batch.Any(r => r.InstallState == RowInstallState.Failed);
        var active = IsMainWindowActive();
        _taskbarFailed = failed && !active;
        RefreshTaskbar();

        if (batch.Count > 0 && !active)
            TaskbarFlashRequested?.Invoke();
    }

    /// <summary>The window came to the front: the red bar has been seen.</summary>
    public void AcknowledgeTaskbarFailure()
    {
        if (!_taskbarFailed)
            return;

        _taskbarFailed = false;
        RefreshTaskbar();
    }

    /// <summary>Raised on the UI thread when a run ended while the main window was not in front; the window flashes its taskbar button.</summary>
    public event Action? TaskbarFlashRequested;
}
