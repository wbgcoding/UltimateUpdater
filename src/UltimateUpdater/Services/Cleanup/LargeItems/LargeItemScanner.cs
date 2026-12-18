using System.Collections.Concurrent;
using System.IO;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Services.Cleanup.LargeItems;

/// <summary>One file or folder of the storage usage list. <see cref="Bytes"/> is the space it takes up on
/// the drive (allocated size, the unit a clean frees); <see cref="IsProtected"/> items can be looked at only.</summary>
internal sealed record LargeItem(string Path, long Bytes, DateTime LastWrite, bool IsProtected);

/// <summary>The result of one drive scan: the largest files, the largest folders, and how many folders could
/// not be read (their content is missing from every figure).</summary>
internal sealed record LargeItemReport(
    IReadOnlyList<LargeItem> Files, IReadOnlyList<LargeItem> Folders, int Unreadable);

/// <summary>What a running scan reports through the optional progress callback of <see cref="LargeItemScanner.ScanAsync(string, int, IProgress{LargeItemProgress}?, CancellationToken)"/>.</summary>
internal readonly record struct LargeItemProgress(string CurrentFolder, long Files, long Bytes, int Unreadable);

/// <summary>
/// Finds the largest files and folders of one drive, read only. The walk is a tree reduction over a shared stack
/// of folders: several worker threads take a folder, add up its files, push its sub-folders and, when the last
/// child of a folder is done, fold the folder into its parent (so the order of the work never changes a figure).
/// A deep tree cannot overflow the call stack, a reparse point (junction, symlink, mount point) is never entered,
/// a folder that cannot be listed is counted and skipped, and every worker runs in Windows background mode so the
/// machine stays usable. A folder is left out of the list when one of its children already holds 90 % of it, so
/// "C:\Users" and "C:\Users\me" do not repeat what the deepest folder shows anyway. The lists can be read while the
/// walk runs (<see cref="LargeItemScan.Snapshot"/>): they only ever grow towards the final result.
/// </summary>
internal static class LargeItemScanner
{
    /// <summary>How many files and how many folders are kept.</summary>
    internal const int DefaultTop = 100;

    /// <summary>Worker threads per drive: enough to keep a fast disk's queue busy, few enough that several
    /// drives scanned together do not starve the machine.</summary>
    internal static int DefaultParallelism { get; } = Math.Clamp(Environment.ProcessorCount, 2, 8);

    private const double DominantShare = 0.9;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Starts a scan of <paramref name="driveRoot"/> and returns at once; read it through the handle.</summary>
    public static LargeItemScan Start(string driveRoot, int top, int parallelism, CancellationToken cancellationToken) =>
        Start(driveRoot, top, parallelism, LargeItemProtection.IsProtected, cancellationToken);

    /// <summary>The scan with the protection rule replaced (tests plant a tree below a folder the real rule would
    /// protect).</summary>
    internal static LargeItemScan Start(
        string driveRoot, int top, int parallelism, Func<string, bool, bool> isProtected, CancellationToken cancellationToken)
    {
        if (!IsScannableRoot(driveRoot))
            return LargeItemScan.Completed(driveRoot, new LargeItemReport([], [], 0));

        var run = new Run(
            RootWithSeparator(driveRoot), Math.Max(1, top), Math.Clamp(parallelism, 1, 64), isProtected, cancellationToken);
        return new LargeItemScan(driveRoot, UsedSpace(driveRoot), run.Snapshot, run.Start());
    }

    public static Task<LargeItemReport> ScanAsync(
        string driveRoot, int top, IProgress<LargeItemProgress>? progress, CancellationToken cancellationToken) =>
        ScanAsync(driveRoot, top, progress, LargeItemProtection.IsProtected, cancellationToken);

    /// <summary>The scan to its end, with the protection rule replaced (tests).</summary>
    internal static Task<LargeItemReport> ScanAsync(
        string driveRoot, int top, IProgress<LargeItemProgress>? progress, Func<string, bool, bool> isProtected,
        CancellationToken cancellationToken) =>
        ScanAsync(driveRoot, top, DefaultParallelism, progress, isProtected, cancellationToken);

    /// <summary>The scan to its end with an explicit number of worker threads (1 = one thread, the reference the
    /// parallel result is compared with).</summary>
    internal static async Task<LargeItemReport> ScanAsync(
        string driveRoot, int top, int parallelism, IProgress<LargeItemProgress>? progress,
        Func<string, bool, bool> isProtected, CancellationToken cancellationToken)
    {
        var scan = Start(driveRoot, top, parallelism, isProtected, cancellationToken);
        if (progress is null)
            return await scan.Completion.ConfigureAwait(false);

        using var stopTicker = new CancellationTokenSource();
        var ticker = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(ProgressInterval, stopTicker.Token).ConfigureAwait(false);
                    var now = scan.Snapshot();
                    progress.Report(new LargeItemProgress(now.CurrentFolder, now.FileCount, now.Bytes, now.Report.Unreadable));
                }
            }
            catch (OperationCanceledException)
            {
                // the scan ended
            }
        }, CancellationToken.None);

        try
        {
            return await scan.Completion.ConfigureAwait(false);
        }
        finally
        {
            await stopTicker.CancelAsync().ConfigureAwait(false);
            await ticker.ConfigureAwait(false);
        }
    }

    private static string RootWithSeparator(string driveRoot)
    {
        var rootPath = Path.GetFullPath(driveRoot);
        return rootPath.EndsWith(Path.DirectorySeparatorChar) ? rootPath : rootPath + Path.DirectorySeparatorChar;
    }

    /// <summary>Total minus free space of the drive, 0 when it cannot be asked (a plain folder in a test).</summary>
    private static long UsedSpace(string driveRoot)
    {
        try
        {
            var drive = new DriveInfo(driveRoot);
            return drive.IsReady ? Math.Max(0, drive.TotalSize - drive.TotalFreeSpace) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private static bool IsScannableRoot(string driveRoot)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(driveRoot) && Path.IsPathFullyQualified(driveRoot)
                && Directory.Exists(driveRoot)
                && (File.GetAttributes(driveRoot) & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>One folder of the walk. The totals are updated with interlocked operations by the worker that
    /// finishes a child; <see cref="Pending"/> counts the folder itself plus its not yet finished sub-folders.</summary>
    private sealed class Node(string path, Node? parent)
    {
        public readonly string Path = path;
        public readonly Node? Parent = parent;
        public long Bytes;
        public long LargestChild;
        public long LastWriteTicks;
        public int Pending;
    }

    private sealed class Run
    {
        private readonly string _root;
        private readonly int _workers;
        private readonly Func<string, bool, bool> _isProtected;
        private readonly CancellationTokenSource _stop;
        private readonly CancellationToken _outer;
        private readonly TopList _files;
        private readonly TopList _folders;
        private readonly BlockingCollection<Node> _queue = new(new ConcurrentStack<Node>());
        private readonly ConcurrentDictionary<string, bool> _protection = new(StringComparer.OrdinalIgnoreCase);
        private long _fileCount;
        private long _byteCount;
        private int _unreadable;
        private int _outstanding;
        private string _current = string.Empty;
        private Exception? _fault;

        public Run(string root, int top, int workers, Func<string, bool, bool> isProtected, CancellationToken cancellationToken)
        {
            _root = root;
            _workers = workers;
            _isProtected = isProtected;
            _outer = cancellationToken;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _files = new TopList(top);
            _folders = new TopList(top);
        }

        public Task<LargeItemReport> Start()
        {
            _outstanding = 1;
            _queue.Add(new Node(_root, null));

            var threads = new Task[_workers];
            for (var i = 0; i < threads.Length; i++)
                threads[i] = Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            return Task.Run(async () =>
            {
                try
                {
                    await Task.WhenAll(threads).ConfigureAwait(false);
                }
                finally
                {
                    _stop.Dispose();
                }

                _outer.ThrowIfCancellationRequested();
                if (_fault is { } fault)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(fault);

                return Build(_files.Items(), _folders.Items());
            }, CancellationToken.None);
        }

        public LargeItemSnapshot Snapshot()
        {
            var report = Build(_files.Items(), _folders.Items());
            return new LargeItemSnapshot(
                report, _current, Interlocked.Read(ref _fileCount), Interlocked.Read(ref _byteCount));
        }

        private LargeItemReport Build(IReadOnlyList<Candidate> files, IReadOnlyList<Candidate> folders) =>
            new(files.Select(c => ToItem(c, isFolder: false)).ToList(),
                folders.Select(c => ToItem(c, isFolder: true)).ToList(),
                Volatile.Read(ref _unreadable));

        private LargeItem ToItem(Candidate candidate, bool isFolder)
        {
            // The protection check opens the item, so it is asked once per item however often a snapshot is built.
            var key = (isFolder ? "D|" : "F|") + candidate.Path;
            if (!_protection.TryGetValue(key, out var isProtected))
                _protection[key] = isProtected = _isProtected(candidate.Path, isFolder);

            return new LargeItem(candidate.Path, candidate.Bytes, ToLocal(candidate.LastWriteUtc), isProtected);
        }

        private void Work()
        {
            // The mode belongs to this thread, so the whole synchronous worker sits inside one scope.
            using var background = BackgroundWork.Enter();
            try
            {
                foreach (var node in _queue.GetConsumingEnumerable(_stop.Token))
                {
                    try
                    {
                        Process(node);
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref _outstanding) == 0)
                            _queue.CompleteAdding();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // stopped: the other workers see the same token
            }
            catch (Exception ex)
            {
                // an unexpected failure ends the whole scan; the first one is rethrown to the caller
                Interlocked.CompareExchange(ref _fault, ex, null);
                _stop.Cancel();
            }
        }

        private void Process(Node node)
        {
            var token = _stop.Token;
            token.ThrowIfCancellationRequested();
            _current = node.Path;

            long bytes = 0, largest = 0, newest = 0, count = 0;
            var unreadableHere = false;
            foreach (var entry in AllocatedSizeListing.Entries(
                         node.Path, () => unreadableHere = true, AllocatedSizeListing.ScanLinkCheckFloorBytes))
            {
                if ((++count & 0x3FF) == 0)
                    token.ThrowIfCancellationRequested();

                bytes += entry.Allocated;
                if (entry.Allocated > largest)
                    largest = entry.Allocated;
                if (entry.LastWriteUtc.Ticks > newest)
                    newest = entry.LastWriteUtc.Ticks;

                if (_files.WouldKeep(entry.Allocated))
                    _files.Offer(new Candidate(System.IO.Path.Combine(node.Path, entry.Name), entry.Allocated, entry.LastWriteUtc));
            }

            var subFolders = SafeEnumerate.Directories(node.Path, () => unreadableHere = true).ToList();
            if (unreadableHere)
                Interlocked.Increment(ref _unreadable);

            Interlocked.Add(ref _fileCount, count);
            Interlocked.Add(ref _byteCount, bytes);
            Interlocked.Add(ref node.Bytes, bytes);
            AtomicMax(ref node.LargestChild, largest);
            AtomicMax(ref node.LastWriteTicks, newest);

            // Set before the children are published, so none of them can finish a node that is still counting.
            node.Pending = subFolders.Count + 1;
            foreach (var sub in subFolders)
            {
                Interlocked.Increment(ref _outstanding);
                _queue.Add(new Node(sub, node), token);
            }

            Finish(node);
        }

        /// <summary>One part of the node is done (its own files, or one child). When that was the last part the
        /// node is complete: it joins its parent's sum and, unless one child holds 90 % of it, the folder list.</summary>
        private void Finish(Node? node)
        {
            while (node is not null)
            {
                if (Interlocked.Decrement(ref node.Pending) != 0)
                    return;

                var bytes = Volatile.Read(ref node.Bytes);
                var largestChild = Volatile.Read(ref node.LargestChild);
                var lastWrite = Volatile.Read(ref node.LastWriteTicks);

                if (node.Parent is not { } parent)
                    return; // the drive root itself is never an entry of the list

                Interlocked.Add(ref parent.Bytes, bytes);
                AtomicMax(ref parent.LargestChild, bytes);
                AtomicMax(ref parent.LastWriteTicks, lastWrite);

                var dominated = bytes > 0 && largestChild >= bytes * DominantShare;
                if (bytes > 0 && !dominated && _folders.WouldKeep(bytes))
                    _folders.Offer(new Candidate(node.Path, bytes, new DateTime(lastWrite, DateTimeKind.Utc)));

                node = parent;
            }
        }

        private static void AtomicMax(ref long target, long value)
        {
            var seen = Volatile.Read(ref target);
            while (value > seen)
            {
                var before = Interlocked.CompareExchange(ref target, value, seen);
                if (before == seen)
                    return;
                seen = before;
            }
        }
    }

    private readonly record struct Candidate(string Path, long Bytes, DateTime LastWriteUtc);

    /// <summary>The N largest candidates seen so far, a min-heap on the size so the smallest is dropped first.
    /// Safe for several writers and a reader; <see cref="WouldKeep"/> answers from a volatile floor without the lock,
    /// so the common "too small" case costs nothing.</summary>
    private sealed class TopList(int capacity)
    {
        private readonly PriorityQueue<Candidate, long> _heap = new();
        private readonly object _gate = new();
        private long _floor;

        public bool WouldKeep(long bytes) => bytes > Volatile.Read(ref _floor);

        public void Offer(Candidate candidate)
        {
            lock (_gate)
            {
                if (_heap.Count >= capacity)
                {
                    if (candidate.Bytes <= _heap.Peek().Bytes)
                        return;
                    _heap.Dequeue();
                }

                _heap.Enqueue(candidate, candidate.Bytes);
                Volatile.Write(ref _floor, _heap.Count >= capacity ? _heap.Peek().Bytes : 0);
            }
        }

        /// <summary>The kept candidates, biggest first (equal sizes by path, so the order is the same every time).</summary>
        public IReadOnlyList<Candidate> Items()
        {
            Candidate[] copy;
            lock (_gate)
                copy = _heap.UnorderedItems.Select(item => item.Element).ToArray();

            return copy
                .OrderByDescending(candidate => candidate.Bytes)
                .ThenBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    private static DateTime ToLocal(DateTime utc) =>
        utc <= DateTime.FromFileTimeUtc(0) ? DateTime.MinValue : utc.ToLocalTime();
}
