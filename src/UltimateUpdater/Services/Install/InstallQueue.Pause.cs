namespace UltimateUpdater.Services.Install;

public sealed partial class InstallQueue
{
    /// <summary>
    /// The queue-wide hold: while closed, no item starts that has not started yet (an item already running
    /// finishes). One gate for the in-process lanes; the elevated batch is paused through its job handle, which
    /// closes the worker's own gate, so both halves hold together.
    /// </summary>
    private readonly PauseGate _pause = new();

    /// <summary>True while the queue holds back items that have not started.</summary>
    public bool IsPaused => _pause.IsPaused;

    /// <summary>Raised (on whatever thread asked) when the hold is set or lifted, with the new state.</summary>
    public event Action<bool>? PausedChanged;

    /// <summary>Holds back every item that has not started; the running ones finish. A no-op while already paused.</summary>
    public void Pause() => SetPaused(true);

    /// <summary>Lets the held items start again, in their queue order. A no-op while running.</summary>
    public void Resume() => SetPaused(false);

    private void SetPaused(bool paused)
    {
        lock (_queueLock)
        {
            if (_pause.IsPaused == paused)
                return;

            if (paused)
                _pause.Pause();
            else
                _pause.Resume();

            // Called inside the lock on purpose: the handle decides its hold state synchronously, so a pause and a
            // resume reach each running job in the order they were asked, and a batch that starts meanwhile
            // (see RunElevatedBatchAsync) reads the same state under the same lock.
            foreach (var run in _activeRuns)
            {
                if (run.ElevatedHandle is { } handle)
                    _ = paused ? handle.PauseAsync() : handle.ResumeAsync();
            }
        }

        PausedChanged?.Invoke(paused);
    }

    /// <summary>The queue just ran empty: a hold left over from the last run must not silently hold the next one. Caller holds <see cref="_queueLock"/>.</summary>
    private bool ClearPauseWhenIdleLocked()
    {
        if (_activeRuns.Count > 0 || !_pause.IsPaused)
            return false;

        _pause.Resume();
        return true;
    }
}
