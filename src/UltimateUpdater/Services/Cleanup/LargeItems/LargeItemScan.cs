namespace UltimateUpdater.Services.Cleanup.LargeItems;

/// <summary>A look at a running scan: the largest files and folders found so far plus the counters and the folder
/// the walk is in. <see cref="Bytes"/> is the space the files seen so far take up on the drive.</summary>
internal sealed record LargeItemSnapshot(
    LargeItemReport Report, string CurrentFolder, long FileCount, long Bytes);

/// <summary>
/// One drive scan in flight. The scanner threads only update their own counters and lists; whoever shows the
/// scan asks <see cref="Snapshot"/> on its own timer, so nothing is marshalled per item. <see cref="Completion"/>
/// ends with the final report, or is cancelled when the scan was stopped.
/// </summary>
internal sealed class LargeItemScan
{
    private readonly Func<LargeItemSnapshot> _snapshot;

    internal LargeItemScan(string root, long usedBytes, Func<LargeItemSnapshot> snapshot, Task<LargeItemReport> completion)
    {
        Root = root;
        UsedBytes = usedBytes;
        _snapshot = snapshot;
        Completion = completion;
    }

    /// <summary>The drive root being scanned, as given.</summary>
    public string Root { get; }

    /// <summary>The space in use on the drive when the scan began (the progress bar's full length); 0 when unknown.</summary>
    public long UsedBytes { get; }

    public Task<LargeItemReport> Completion { get; }

    /// <summary>The largest files and folders so far. Safe to call from any thread while the scan runs; it builds
    /// two small lists, so a caller on the screen thread should still hand it to a worker.</summary>
    public LargeItemSnapshot Snapshot() => _snapshot();

    /// <summary>A scan that is already done with this report (tests and an unreadable root).</summary>
    internal static LargeItemScan Completed(string root, LargeItemReport report, long usedBytes = 0) =>
        new(root, usedBytes, () => new LargeItemSnapshot(report, string.Empty, 0, 0), Task.FromResult(report));
}
