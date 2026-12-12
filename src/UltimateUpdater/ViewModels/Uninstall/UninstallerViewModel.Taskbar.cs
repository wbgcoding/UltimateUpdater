using System.Windows.Shell;

namespace UltimateUpdater.ViewModels.Uninstall;

// What the uninstaller window's taskbar button shows while the removals run.
public sealed partial class UninstallerViewModel
{
    /// <summary>While the removals run: <see cref="TaskbarItemProgressState.Normal"/> (the row count is known up front). Otherwise none.</summary>
    public TaskbarItemProgressState TaskbarState =>
        IsRunning && Progress is { Total: > 0 } ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.None;

    /// <summary>0 to 1: finished rows of the run over all of its rows.</summary>
    public double TaskbarValue =>
        IsRunning && Progress is { Total: > 0 } run ? (double)run.Finished / run.Total : 0.0;

    /// <summary>Raised on the UI thread when the removals ended; the window flashes its button unless it is in front.</summary>
    public event Action? TaskbarFlashRequested;

    internal void RefreshTaskbar()
    {
        OnPropertyChanged(nameof(TaskbarState));
        OnPropertyChanged(nameof(TaskbarValue));
    }

    private void NoteTaskbarRunChange(bool running)
    {
        RefreshTaskbar();
        if (!running && Progress is { Total: > 0 })
            TaskbarFlashRequested?.Invoke();
    }
}
