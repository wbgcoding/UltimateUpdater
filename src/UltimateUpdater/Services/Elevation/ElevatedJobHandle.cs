namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// A grip on one job already with the elevated helper, so the caller can hold or stop it while it runs.
/// Handed to <see cref="ElevatedHost.RunAsync"/>, which fills it in once the job is sent. Every method is
/// safe to call before that (a hold or a stop is remembered and applied then) and after the job has
/// finished (it does nothing).
/// </summary>
public sealed class ElevatedJobHandle
{
    private readonly object _lock = new();

    /// <summary>Held across "decide the hold state, then send it" for pause, resume and the replay in
    /// <see cref="Attach(ElevatedHost, string)"/>, so the worker receives them in the order the state was
    /// decided. Otherwise a resume could overtake the replayed pause and leave the worker paused while the
    /// UI shows the run as going.</summary>
    private readonly SemaphoreSlim _controlOrder = new(1, 1);

    private Func<string, string, string?, string?, Task>? _send;
    private string? _id;
    private bool _held;
    private bool _cancelRequested;
    private bool _cancelAsked;
    private List<(string SourceId, string ItemId)>? _pendingItemCancels;

    /// <summary>
    /// Called by the host once the job has an id. Whatever was asked before that (a pause while the previous
    /// target was still finishing, a stop while the elevation prompt was open) is applied now, because a
    /// control naming an id the worker has never seen is dropped.
    /// </summary>
    internal void Attach(ElevatedHost host, string id) =>
        Attach((jobId, action, sourceId, itemId) => host.SendControlAsync(jobId, action, sourceId, itemId), id);

    /// <summary>The same, with the send given as a function so the ordering can be tested without a pipe.</summary>
    internal void Attach(Func<string, string, string?, string?, Task> send, string id)
    {
        bool cancel;
        (string SourceId, string ItemId)[] itemCancels;

        // Taken before the id is published and released after the pause went out, so a resume asked in between
        // is sent after the pause. When another control holds the gate, the replay queues behind it and
        // re-reads the state when its turn comes.
        var ordered = _controlOrder.Wait(0);
        lock (_lock)
        {
            _send = send;
            _id = id;
            cancel = _cancelRequested;
            itemCancels = _pendingItemCancels?.ToArray() ?? [];
            _pendingItemCancels = null;
        }

        _ = ReplayAsync(send, id, ordered, cancel, itemCancels);
    }

    /// <summary>The pause first (a stop must not arrive before the hold it belongs after), then the item
    /// stops, then the whole-job stop, all inside the gate.</summary>
    private async Task ReplayAsync(
        Func<string, string, string?, string?, Task> send, string id, bool alreadyOrdered, bool cancel,
        (string SourceId, string ItemId)[] itemCancels)
    {
        if (!alreadyOrdered)
            await _controlOrder.WaitAsync();

        try
        {
            // Read again inside the gate: the last state asked for wins.
            bool pause;
            lock (_lock)
                pause = _held && !_cancelAsked;

            if (pause)
                await send(id, "pause", null, null);

            foreach (var (sourceId, itemId) in itemCancels)
                await send(id, "cancel-item", sourceId, itemId);

            if (cancel)
                await send(id, "cancel", null, null);
        }
        finally
        {
            _controlOrder.Release();
        }
    }

    public async Task PauseAsync()
    {
        await _controlOrder.WaitAsync();
        try
        {
            lock (_lock)
                _held = true;

            await ControlAsync("pause");
        }
        finally
        {
            _controlOrder.Release();
        }
    }

    public async Task ResumeAsync()
    {
        await _controlOrder.WaitAsync();
        try
        {
            lock (_lock)
                _held = false;

            await ControlAsync("resume");
        }
        finally
        {
            _controlOrder.Release();
        }
    }

    public async Task CancelAsync()
    {
        lock (_lock)
        {
            if (_send is null)
            {
                _cancelRequested = true;
                return;
            }

            _cancelAsked = true;
        }

        // Behind the gate, so it can never overtake a pause that is still being replayed.
        await _controlOrder.WaitAsync();
        try
        {
            await ControlAsync("cancel");
        }
        finally
        {
            _controlOrder.Release();
        }
    }

    /// <summary>Stops just one item inside this job; the worker keeps working through the rest. An item that
    /// already finished or was never part of this job is ignored, the same "unknown key, not an error" rule
    /// as <see cref="ElevatedWorker.Control"/>. Asked before the job is out, it is remembered and sent right
    /// after.</summary>
    public Task CancelItemAsync(string sourceId, string itemId)
    {
        Func<string, string, string?, string?, Task> send;
        string id;
        lock (_lock)
        {
            if (_send is null || _id is null)
            {
                (_pendingItemCancels ??= []).Add((sourceId, itemId));
                return Task.CompletedTask;
            }

            send = _send;
            id = _id;
        }

        return send(id, "cancel-item", sourceId, itemId);
    }

    private Task ControlAsync(string action)
    {
        Func<string, string, string?, string?, Task> send;
        string id;
        lock (_lock)
        {
            if (_send is null || _id is null)
                return Task.CompletedTask;

            send = _send;
            id = _id;
        }

        return send(id, action, null, null);
    }
}
