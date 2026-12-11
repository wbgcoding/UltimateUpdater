using System.Diagnostics;
using System.IO;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Services.Cleanup.LargeItems;

/// <summary>One file or folder of the "What else is big?" list. <see cref="Bytes"/> is the space it takes up on
/// the drive (allocated size, the unit a clean frees); <see cref="IsProtected"/> items can be looked at only.</summary>
internal sealed record LargeItem(string Path, long Bytes, DateTime LastWrite, bool IsProtected);

/// <summary>The result of one drive scan: the largest files, the largest folders, and how many folders could
/// not be read (their content is missing from every figure).</summary>
internal sealed record LargeItemReport(
    IReadOnlyList<LargeItem> Files, IReadOnlyList<LargeItem> Folders, int Unreadable);

/// <summary>What a running scan reports about every 250 ms.</summary>
internal readonly record struct LargeItemProgress(string CurrentFolder, long Files, long Bytes, int Unreadable);

/// <summary>
/// Finds the largest files and folders of one drive, read only. One pass with an explicit stack (a deep tree
/// cannot overflow the call stack), folder sizes are the sum of their children, a reparse point (junction,
/// symlink, mount point) is never entered, a folder that cannot be listed is counted and skipped, and the walk
/// runs in Windows background mode so the machine stays usable. A folder is left out of the list when one of
/// its children already holds 90 % of it, so "C:\Users" and "C:\Users\me" do not repeat what the deepest folder
/// shows anyway.
/// </summary>
internal static class LargeItemScanner
{
    /// <summary>How many files and how many folders are kept.</summary>
    internal const int DefaultTop = 100;

    private const double DominantShare = 0.9;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

    public static Task<LargeItemReport> ScanAsync(
        string driveRoot, int top, IProgress<LargeItemProgress>? progress, CancellationToken cancellationToken) =>
        ScanAsync(driveRoot, top, progress, LargeItemProtection.IsProtected, cancellationToken);

    /// <summary>The scan with the protection rule replaced (tests plant a tree below a folder the real rule would
    /// protect).</summary>
    internal static Task<LargeItemReport> ScanAsync(
        string driveRoot, int top, IProgress<LargeItemProgress>? progress, Func<string, bool, bool> isProtected,
        CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            // The mode belongs to this thread, so the whole synchronous walk sits inside one scope.
            using var background = BackgroundWork.Enter();
            return Scan(driveRoot, Math.Max(1, top), progress, isProtected, cancellationToken);
        }, cancellationToken);

    private sealed class Node(string path, Node? parent)
    {
        public string Path { get; } = path;
        public Node? Parent { get; } = parent;
        public long Bytes { get; set; }
        public long LargestChild { get; set; }
        public DateTime LastWrite { get; set; } = DateTime.MinValue;
        public bool Entered { get; set; }
    }

    private static LargeItemReport Scan(
        string driveRoot, int top, IProgress<LargeItemProgress>? progress, Func<string, bool, bool> isProtected,
        CancellationToken ct)
    {
        var files = new TopList(top);
        var folders = new TopList(top);
        var unreadable = 0;

        if (!IsScannableRoot(driveRoot))
            return new LargeItemReport([], [], 0);

        long fileCount = 0;
        long byteCount = 0;
        var clock = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        var pending = new Stack<Node>();
        var rootPath = Path.GetFullPath(driveRoot);
        if (!rootPath.EndsWith(Path.DirectorySeparatorChar))
            rootPath += Path.DirectorySeparatorChar;
        pending.Push(new Node(rootPath, null));

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var node = pending.Pop();

            if (node.Entered)
            {
                Finish(node, folders);
                continue;
            }

            node.Entered = true;
            pending.Push(node);

            var unreadableHere = false;
            foreach (var entry in AllocatedSizeListing.Entries(node.Path, () => unreadableHere = true))
            {
                if ((++fileCount & 0x3FF) == 0)
                    ct.ThrowIfCancellationRequested();

                node.Bytes += entry.Allocated;
                byteCount += entry.Allocated;
                node.LargestChild = Math.Max(node.LargestChild, entry.Allocated);
                if (entry.LastWriteUtc > node.LastWrite)
                    node.LastWrite = entry.LastWriteUtc;

                if (files.WouldKeep(entry.Allocated))
                    files.Add(new Candidate(Path.Combine(node.Path, entry.Name), entry.Allocated, entry.LastWriteUtc));
            }

            var subFolders = SafeEnumerate.Directories(node.Path, () => unreadableHere = true).ToList();
            if (unreadableHere)
                unreadable++;

            foreach (var sub in subFolders)
                pending.Push(new Node(sub, node));

            if (clock.Elapsed - lastReport >= ProgressInterval)
            {
                lastReport = clock.Elapsed;
                progress?.Report(new LargeItemProgress(node.Path, fileCount, byteCount, unreadable));
            }
        }

        progress?.Report(new LargeItemProgress(string.Empty, fileCount, byteCount, unreadable));
        ct.ThrowIfCancellationRequested();
        return new LargeItemReport(
            files.Build(isProtected, isFolder: false), folders.Build(isProtected, isFolder: true), unreadable);
    }

    /// <summary>The node is complete: its children were all added. It joins its parent's sum and, unless one
    /// child holds 90 % of it, the folder list.</summary>
    private static void Finish(Node node, TopList folders)
    {
        if (node.Parent is { } parent)
        {
            parent.Bytes += node.Bytes;
            parent.LargestChild = Math.Max(parent.LargestChild, node.Bytes);
            if (node.LastWrite > parent.LastWrite)
                parent.LastWrite = node.LastWrite;
        }
        else
        {
            return; // the drive root itself is never an entry of the list
        }

        var dominated = node.Bytes > 0 && node.LargestChild >= node.Bytes * DominantShare;
        if (node.Bytes > 0 && !dominated && folders.WouldKeep(node.Bytes))
            folders.Add(new Candidate(node.Path, node.Bytes, node.LastWrite));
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

    private readonly record struct Candidate(string Path, long Bytes, DateTime LastWriteUtc);

    /// <summary>The N largest candidates seen so far, a min-heap on the size so the smallest is dropped first.</summary>
    private sealed class TopList(int capacity)
    {
        private readonly PriorityQueue<Candidate, long> _heap = new();

        public bool WouldKeep(long bytes) => bytes > 0 && (_heap.Count < capacity || bytes > _heap.Peek().Bytes);

        public void Add(Candidate candidate)
        {
            if (_heap.Count >= capacity)
                _heap.Dequeue();
            _heap.Enqueue(candidate, candidate.Bytes);
        }

        public IReadOnlyList<LargeItem> Build(Func<string, bool, bool> isProtected, bool isFolder)
        {
            var items = new List<Candidate>(_heap.Count);
            while (_heap.TryDequeue(out var candidate, out _))
                items.Add(candidate);

            return items
                .OrderByDescending(candidate => candidate.Bytes)
                .Select(candidate => new LargeItem(
                    candidate.Path, candidate.Bytes, ToLocal(candidate.LastWriteUtc), isProtected(candidate.Path, isFolder)))
                .ToList();
        }

        private static DateTime ToLocal(DateTime utc) =>
            utc <= DateTime.FromFileTimeUtc(0) ? DateTime.MinValue : utc.ToLocalTime();
    }
}
