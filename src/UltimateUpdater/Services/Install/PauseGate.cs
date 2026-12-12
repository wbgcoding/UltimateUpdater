namespace UltimateUpdater.Services.Install;

/// <summary>
/// A hold that long work checks between steps. Open means "keep going", closed means "wait here", so
/// pausing costs nothing while running and needs no polling loop of its own.
/// Cancellation is deliberately NOT folded in: a paused pass that is then stopped must leave the wait with
/// an <see cref="OperationCanceledException"/>, which is what <see cref="Wait"/> does when the token fires.
/// </summary>
public sealed class PauseGate
{
    private readonly ManualResetEventSlim _open = new(initialState: true);
    private readonly Lock _gate = new();
    private TaskCompletionSource? _released;

    public bool IsPaused => !_open.IsSet;

    public void Pause()
    {
        lock (_gate)
        {
            _open.Reset();
            _released ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        TaskCompletionSource? released;
        lock (_gate)
        {
            _open.Set();
            released = _released;
            _released = null;
        }

        released?.TrySetResult();
    }

    /// <summary>The async twin of <see cref="Wait"/>: returns at once when running, waits without holding a thread while paused, throws when the token is cancelled.</summary>
    public Task WaitAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_released is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }

            return _released.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Blocks while paused. Returns at once when running, throws when the token is cancelled.</summary>
    public void Wait(CancellationToken cancellationToken)
    {
        if (_open.IsSet)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        _open.Wait(cancellationToken);
    }

    /// <summary>Like <see cref="Wait"/>, and tells whether it really had to wait: a caller that must look at the world
    /// again after a pause (a browser that may have been opened meanwhile) does so only then.</summary>
    public bool WaitReportingPause(CancellationToken cancellationToken)
    {
        if (_open.IsSet)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }

        _open.Wait(cancellationToken);
        return true;
    }
}
