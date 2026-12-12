using System.IO;
using System.IO.Enumeration;

namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    /// <summary>The fixed list for every ordinary target; discovered fresh for <see cref="CleanupKind.AppCacheSweep"/>,
    /// re-discovered rather than cached, so a clean run sees exactly what is on disk right now.</summary>
    private static IReadOnlyList<string> ResolveDirectories(CleanupTarget target, CancellationToken cancellationToken) =>
        target.Kind == CleanupKind.AppCacheSweep
            // A discovered root that is itself excluded (Temp and the pip cache are catalogue folders with
            // their own rows) would be walked in full only to drop every file again.
            ? AppCacheDiscovery.DiscoverCacheDirectories(cancellationToken)
                .Where(d => !IsExcluded(d, target.ExcludedDirectories))
                .ToList()
            : target.Directories;

    /// <summary>Detail-list rows above this are folded into one "…and N more" summary;
    /// large enough that "app-cache-sweep" or "user-temp" on a heavily-used machine still shows everything
    /// worth seeing, small enough that the elevated pipe never has to carry an unbounded list.</summary>
    private const int MaxEntries = 500;

    /// <summary>
    /// Which detail-list row a file belongs to: for
    /// <see cref="CleanupKind.AppCacheSweep"/>, <paramref name="root"/> already IS one program's own cache
    /// folder (see <see cref="AppCacheDiscovery"/>), so every file under it shares that one row. For an
    /// ordinary <see cref="CleanupKind.Directories"/> root: a shared location like %TEMP% that many
    /// unrelated programs write into: the row is the file's own first-level subfolder, falling back to
    /// the root itself for a file sitting loose directly inside it.
    /// </summary>
    private static string BucketFor(string root, string file, bool isAppCacheSweep)
    {
        if (isAppCacheSweep)
            return root;

        var relative = Path.GetRelativePath(root, file);
        var separatorIndex = relative.IndexOf(Path.DirectorySeparatorChar);
        return separatorIndex < 0 ? root : Path.Combine(root, relative[..separatorIndex]);
    }

    /// <summary>
    /// The same question for a SUBDIRECTORY rather than a file. It cannot share <see cref="BucketFor"/>:
    /// a first-level folder has no separator in its relative path, so that method would answer "the root"
    /// for the very folder whose own files it buckets under <c>root\folder</c>.
    /// </summary>
    private static string BucketForDirectory(string root, string directory, bool isAppCacheSweep)
    {
        if (isAppCacheSweep)
            return root;

        var relative = Path.GetRelativePath(root, directory);
        var separatorIndex = relative.IndexOf(Path.DirectorySeparatorChar);
        return Path.Combine(root, separatorIndex < 0 ? relative : relative[..separatorIndex]);
    }

    /// <summary>The safety gate for one directory of a target. A catalogue folder that exists on disk but is
    /// refused is logged with the rule that refused it, so the support log explains a row that reads "nothing
    /// found". The discovered folders of the cache sweep are not logged: nearly all of them fail the name test.</summary>
    private bool IsTargetDirectorySafe(CleanupTarget target, string directory)
    {
        var safe = target.DriverInstallerFolders
            ? CleanupSafety.IsDriverInstallerLeftover(directory, out var reason)
            : CleanupSafety.IsSafeToEmpty(directory, out reason);
        if (safe)
            return true;

        if (target.Kind == CleanupKind.Directories && Directory.Exists(directory))
            logging.Info($"cleanup target {target.Id} refused: {reason} ('{directory}')");

        return false;
    }

    /// <summary>The moment before which a file must have been created AND last written to be taken, or null
    /// when the target has no age rule.</summary>
    internal static DateTime? AgeCutoffUtc(CleanupTarget target, DateTime nowUtc) =>
        target.MinFileAge is { } age ? nowUtc - age : null;

    /// <summary>The cutoff for one folder of the target: its own longer age when the target names one, otherwise
    /// the row's. An own age shorter than the row's is ignored, so it can only ever protect more.</summary>
    internal static DateTime? AgeCutoffUtc(CleanupTarget target, string directory, DateTime nowUtc)
    {
        var rowCutoff = AgeCutoffUtc(target, nowUtc);
        if (target.DirectoryMinFileAge.Count == 0 || !target.DirectoryMinFileAge.TryGetValue(directory, out var own))
            return rowCutoff;

        var ownCutoff = nowUtc - own;
        return rowCutoff is { } row && row < ownCutoff ? row : ownCutoff;
    }

    /// <summary>True when a listed file lies inside the age window. A stamp that is unset (the FILETIME epoch
    /// of 1601) or lies in the future cannot be trusted and reads as young: keep it.</summary>
    internal static bool IsTooNew(DateTime creationUtc, DateTime lastWriteUtc, DateTime cutoffUtc) =>
        creationUtc.Year <= 1601 || lastWriteUtc.Year <= 1601 || creationUtc > cutoffUtc || lastWriteUtc > cutoffUtc;

    private CleanupScanResult ScanDirectories(CleanupTarget target, CancellationToken cancellationToken)
    {
        var cutoff = AgeCutoffUtc(target, DateTime.UtcNow);
        var tooNew = 0;
        long bytes = 0;
        var files = 0;
        var isAppCacheSweep = target.Kind == CleanupKind.AppCacheSweep;
        var buckets = new Dictionary<string, EntryAccumulator>(StringComparer.OrdinalIgnoreCase);
        var identities = new HashSet<(uint VolumeSerial, ulong FileIndex)>();

        foreach (var directory in ResolveDirectories(target, cancellationToken))
        {
            if (!IsTargetDirectorySafe(target, directory))
                continue;

            // Two spellings of one folder (an 8.3 %TEMP%, other casing) are measured once, under the first
            // spelling, which is also the one the clean keeps; otherwise every figure doubles and a row
            // excluded under one spelling would still be cleaned under the other.
            if (CleanupSafety.TryReadDirectoryIdentity(directory, out var identity) && !identities.Add(identity))
                continue;

            var directoryCutoff = AgeCutoffUtc(target, directory, DateTime.UtcNow);

            // Size and write time come out of the directory listing itself; asking each file again
            // (a FileInfo per file) was one more disk round trip per file on a tree of hundreds of thousands.
            foreach (var found in EnumerateFileDetails(
                         directory, target.ExcludedBelow(directory), cancellationToken, measureAllocation: true))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var file = found.Path;
                if (!CleanupSafety.IsDeletableFile(directory, file))
                    continue;

                // Measured by the same rule the clean applies, so the figure is what a run would free.
                if (directoryCutoff is { } limit && IsTooNew(found.CreationUtc, found.LastWriteUtc, limit))
                {
                    tooNew++;
                    continue;
                }

                // The space the file takes up on the drive, the unit the clean reports as freed (the listing
                // carries it, so no handle per file; a file with a second name elsewhere counts in full, the clean then frees less).
                bytes += found.Length;
                files++;

                var bucket = BucketFor(directory, file, isAppCacheSweep);
                if (!buckets.TryGetValue(bucket, out var accumulator))
                    accumulator = buckets[bucket] = new EntryAccumulator();
                accumulator.Add(found.Length, found.LastWriteUtc, Path.GetExtension(file));
            }
        }

        // The single files a target names: measured by the rule the clean applies, each one its own row.
        foreach (var file in target.Files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!CleanupSafety.IsSafeToDeleteFile(file, out var refusal))
            {
                if (File.Exists(file))
                    logging.Info($"cleanup target {target.Id} refused file: {refusal} ('{file}')");
                continue;
            }

            try
            {
                var info = new FileInfo(file);
                if (info.Directory is null || !CleanupSafety.IsDeletableFile(info.Directory.FullName, file))
                    continue;

                if (cutoff is { } limit && IsTooNew(info.CreationTimeUtc, info.LastWriteTimeUtc, limit))
                {
                    tooNew++;
                    continue;
                }

                var allocated = VerifiedDelete.FreedBytesOf(file);
                bytes += allocated;
                files++;
                if (!buckets.TryGetValue(file, out var accumulator))
                    accumulator = buckets[file] = new EntryAccumulator();
                accumulator.Add(allocated, info.LastWriteTimeUtc, Path.GetExtension(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logging.Info($"cleanup target {target.Id} could not read file '{file}': {ex.Message}");
            }
        }

        if (tooNew > 0)
            logging.Info($"Cleanup: {tooNew} recent file(s) of '{target.Id}' are left out of the figure (younger than {target.MinFileAge}).");

        var (entries, omittedCount, omittedBytes) = CapEntries(buckets
            .Select(kv => kv.Value.ToEntry(kv.Key, isAppCacheSweep))
            .OrderByDescending(e => e.Bytes)
            .ToList());

        return new CleanupScanResult(bytes, files, 0)
        {
            Entries = entries, OmittedEntryCount = omittedCount, OmittedEntryBytes = omittedBytes,
        };
    }

    /// <summary>The row's shown name. A swept cache folder is named after its program only through its parent
    /// ("Cache" alone would repeat on dozens of rows), so a sweep row reads <c>parent\leaf</c>; the row's path
    /// stays the full path.</summary>
    internal static string EntryDisplayName(string path, bool isAppCacheSweep)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar);
        var leaf = Path.GetFileName(trimmed);
        if (!isAppCacheSweep)
            return leaf;

        var parent = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? string.Empty);
        return string.IsNullOrEmpty(parent) ? leaf : Path.Combine(parent, leaf);
    }

    /// <summary>Accumulates one detail-list row while a directory scan walks its files.</summary>
    private sealed class EntryAccumulator
    {
        private long _bytes;
        private int _files;
        private DateTimeOffset _oldest = DateTimeOffset.MaxValue;
        private DateTimeOffset _newest = DateTimeOffset.MinValue;
        private readonly HashSet<string> _extensions = new(StringComparer.OrdinalIgnoreCase);

        public void Add(long size, DateTimeOffset writeTime, string extension)
        {
            _bytes += size;
            _files++;
            if (writeTime < _oldest)
                _oldest = writeTime;
            if (writeTime > _newest)
                _newest = writeTime;
            if (extension.Length > 0)
                _extensions.Add(extension);
        }

        public CleanupEntry ToEntry(string path, bool isAppCacheSweep) => new(
            path, EntryDisplayName(path, isAppCacheSweep), _bytes, _files, _oldest, _newest,
            CleanupEntryClassifier.Classify(path, _extensions));
    }

    /// <summary>Keeps the biggest <see cref="MaxEntries"/> rows (already sorted by size) and folds the rest
    /// into a count/byte total the caller can show as one "…and N more" line, never as fake data.</summary>
    private static (IReadOnlyList<CleanupEntry> Entries, int OmittedCount, long OmittedBytes) CapEntries(
        IReadOnlyList<CleanupEntry> sortedByBytesDescending)
    {
        if (sortedByBytesDescending.Count <= MaxEntries)
            return (sortedByBytesDescending, 0, 0);

        var kept = sortedByBytesDescending.Take(MaxEntries).ToList();
        var omitted = sortedByBytesDescending.Skip(MaxEntries).ToList();
        return (kept, omitted.Count, omitted.Sum(e => e.Bytes));
    }

    /// <summary>Size and count of every file below a folder, links not followed, plus how many of them lie
    /// inside the age window (<paramref name="cutoffUtc"/> null counts none).</summary>
    private (long Bytes, int Files, int Young) MeasureFolder(
        string directory, DateTime? cutoffUtc, CancellationToken cancellationToken,
        Dictionary<string, long>? soleOwned = null)
    {
        long bytes = 0;
        var files = 0;
        var young = 0;

        // A clean command may remove the whole root: that is an empty folder, not a listing failure.
        if (!Directory.Exists(directory))
            return (bytes, files, young);

        foreach (var found in EnumerateFileDetails(directory, [], cancellationToken, measureAllocation: true))
        {
            bytes += found.Length;
            files++;
            if (soleOwned is not null && VerifiedDelete.HasSingleLink(found.Path))
                soleOwned[found.Path] = found.Length;

            if (cutoffUtc is { } limit && IsTooNew(found.CreationUtc, found.LastWriteUtc, limit))
                young++;
        }

        return (bytes, files, young);
    }

    /// <summary>One listed file with the facts the directory listing already carries.</summary>
    private readonly record struct ListedFile(string Path, long Length, DateTime LastWriteUtc, DateTime CreationUtc);

    /// <summary>
    /// Lists every file below a folder, lazily, tolerating an unreadable subtree (which a plain recursive call
    /// cannot) and never entering a link. Each file arrives with its length and times taken from the listing, so
    /// measuring needs no second call per file. <paramref name="measureAllocation"/> swaps the length for the space
    /// the file takes up on the drive, the unit a clean reports as freed (a second name is told apart only for a file
    /// of <see cref="AllocatedSizeListing.ScanLinkCheckFloorBytes"/> or more, as that needs a handle per file; a smaller
    /// one counts in full).
    /// </summary>
    private IEnumerable<ListedFile> EnumerateFileDetails(
        string directory, IReadOnlyList<string> excluded, CancellationToken cancellationToken, bool measureAllocation = false)
    {
        EnumerateFilesHookForTest.Value?.Invoke(directory);
        var allocation = measureAllocation ? new AllocatedSizeLookup(linkCheckFloor: AllocatedSizeListing.ScanLinkCheckFloorBytes) : null;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        IEnumerator<ListedFile> enumerator;
        try
        {
            enumerator = new FileSystemEnumerable<ListedFile>(
                directory,
                static (ref FileSystemEntry entry) =>
                    new ListedFile(
                        entry.ToFullPath(), entry.Length, entry.LastWriteTimeUtc.UtcDateTime,
                        entry.CreationTimeUtc.UtcDateTime),
                options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
                ShouldRecursePredicate = RecursePredicate<ListedFile>(excluded),
            }.GetEnumerator();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logging.Warn($"Cleanup: cannot enumerate '{directory}': {ex.Message}");
            yield break;
        }

        using (enumerator)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                ListedFile current;
                try
                {
                    if (!enumerator.MoveNext())
                        break;

                    current = enumerator.Current;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logging.Warn($"Cleanup: the listing of '{directory}' stopped early: {ex.Message}");
                    break;
                }

                if (excluded.Count > 0 && IsExcluded(current.Path, excluded))
                    continue;

                yield return allocation is null
                    ? current
                    : current with { Length = allocation.Allocated(current.Path, current.Length) };
            }
        }
    }

    /// <summary>Stops a walk from entering an excluded folder: every file below it would be dropped one by one
    /// after being listed. Null (the default, recurse everywhere) when nothing is excluded.</summary>
    private static FileSystemEnumerable<T>.FindPredicate? RecursePredicate<T>(IReadOnlyList<string> excluded) =>
        excluded.Count == 0
            ? null
            : (ref FileSystemEntry entry) => !IsExcluded(entry.ToFullPath(), excluded);

    /// <summary>Every nested subdirectory, any depth: the caller sorts by depth to walk bottom-up.</summary>
    private IEnumerable<string> EnumerateAllDirectories(string directory, IReadOnlyList<string> excluded)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        try
        {
            return new FileSystemEnumerable<string>(
                directory, static (ref FileSystemEntry entry) => entry.ToFullPath(), options)
            {
                ShouldIncludePredicate = excluded.Count == 0
                    ? static (ref FileSystemEntry entry) => entry.IsDirectory
                    : (ref FileSystemEntry entry) => entry.IsDirectory && !IsExcluded(entry.ToFullPath(), excluded),
                ShouldRecursePredicate = RecursePredicate<string>(excluded),
            }.ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logging.Warn($"Cleanup: cannot list '{directory}': {ex.Message}");
            return [];
        }
    }

}
