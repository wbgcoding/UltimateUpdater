using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Main;

// "Pause" beside "Stop all" in the install band: the running updates finish, the next ones wait until "Resume".
public partial class MainViewModel
{
    /// <summary>True while the queue holds back every update that has not started.</summary>
    [ObservableProperty]
    private bool isQueuePaused;

    partial void OnIsQueuePausedChanged(bool value)
    {
        OnPropertyChanged(nameof(QueuePauseText));
        OnPropertyChanged(nameof(QueuePausedText));
        RefreshTaskbar();
    }

    /// <summary>The toggle's label: "Pause" while running, "Resume" while held.</summary>
    public string QueuePauseText => Loc[IsQueuePaused ? "QueueResume" : "QueuePause"];

    /// <summary>"Paused: 3 waiting": how many rows of the batch have not started.</summary>
    public string QueuePausedText =>
        string.Format(Loc["QueuePausedText"], InstallBatch.Count(r => r.InstallState == RowInstallState.Queued));

    /// <summary>Follows the queue's own state, so the end of a run (which lifts a leftover hold) flips the button too. Raised from any thread.</summary>
    private void OnQueuePausedChanged(bool paused)
    {
        if (_dispatcher.CheckAccess())
            IsQueuePaused = paused;
        else
            _dispatcher.BeginInvoke(() => IsQueuePaused = paused);
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (_installQueue.IsPaused)
            _installQueue.Resume();
        else
            _installQueue.Pause();
    }
}
