using System.Windows.Shell;

namespace UltimateUpdater.ViewModels.Cleanup;

// What the cleanup window's taskbar button shows, and the notice a run ends with when nobody is looking at the window.
public partial class CleanupViewModel
{
    /// <summary>Cleaning: <see cref="TaskbarItemProgressState.Normal"/>. Measuring: indeterminate (a scan has no known total). Otherwise none.</summary>
    public TaskbarItemProgressState TaskbarState =>
        Phase == CleanupPhase.Cleaning ? TaskbarItemProgressState.Normal
        : IsScanning ? TaskbarItemProgressState.Indeterminate
        : TaskbarItemProgressState.None;

    /// <summary>0 to 1: the run's progress while cleaning, else 0.</summary>
    public double TaskbarValue =>
        Phase == CleanupPhase.Cleaning ? Math.Clamp(CleanPercent / 100.0, 0, 1) : 0.0;

    private void RefreshTaskbar()
    {
        OnPropertyChanged(nameof(TaskbarState));
        OnPropertyChanged(nameof(TaskbarValue));
    }

    /// <summary>Shows the "Clean up finished: 3.4 GB freed" notice. Set by the owner of the notification service; tests and the review harness leave it empty.</summary>
    public Action<long>? FinishedNotifier { get; set; }

    /// <summary>
    /// Called by the window as a run ends: a run that ended while the window was minimised is told by a notice (the
    /// taskbar button flashes on its own), a stopped run or one that freed nothing stays quiet.
    /// </summary>
    internal void NoteRunEndedOutOfSight(bool windowMinimized)
    {
        if (windowMinimized && !WasStopped && FreedBytes > 0)
            FinishedNotifier?.Invoke(FreedBytes);
    }
}
