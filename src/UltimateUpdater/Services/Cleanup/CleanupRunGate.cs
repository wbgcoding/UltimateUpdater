namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// One cleanup at a time in this process, whoever started it: the cleanup window and an unattended run
/// (<c>CleanupHeadlessRunner</c>) take the same gate, so two runs never delete side by side. Taking it never
/// blocks; a caller that does not get it says "busy" instead of waiting. It is not reentrant: the holder
/// passes its lease on rather than taking the gate a second time.
/// </summary>
public static class CleanupRunGate
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object OwnerLock = new();
    private static string? _owner;

    /// <summary>Who holds the gate right now, or null when it is free.</summary>
    public static string? Owner
    {
        get
        {
            lock (OwnerLock)
                return _owner;
        }
    }

    public static bool IsHeld => Owner is not null;

    /// <summary>Takes the gate without waiting. Null when somebody else holds it; otherwise a lease whose disposal releases it (disposing twice is harmless).</summary>
    public static IDisposable? TryEnter(string owner)
    {
        if (!Gate.Wait(0))
            return null;

        lock (OwnerLock)
            _owner = owner;

        return new Lease();
    }

    private sealed class Lease : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
                return;

            lock (OwnerLock)
                _owner = null;

            Gate.Release();
        }
    }
}
