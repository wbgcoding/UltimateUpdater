using System.IO;
using System.IO.Enumeration;
using Microsoft.Win32.SafeHandles;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Install;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

public sealed record CustomTaskRunResult(int Files, long Bytes, int SkippedFiles, long SkippedBytes, string? RefusedReasonKey);

public sealed partial class CustomCleanupExecutor(LoggingService logging)
{
    private const string FailedKey = "CleanupTargetFailed";

    /// <param name="backgroundPriority">Runs the work thread in background processing mode so the machine stays responsive.</param>
    public Task<CustomTaskRunResult> MeasureAsync(CustomCleanupTask task, CancellationToken ct, bool backgroundPriority = false) =>
        StartAsync(task, measureOnly: true, progress: null, backgroundPriority, ct);

    /// <param name="backgroundPriority">Runs the work thread in background processing mode so the machine stays responsive.</param>
    /// <param name="pause">Held between two files: a closed gate waits there until it opens or the run is stopped.</param>
    public Task<CustomTaskRunResult> RunAsync(
        CustomCleanupTask task, IProgress<CleanupProgress>? progress, CancellationToken ct, bool backgroundPriority = false,
        PauseGate? pause = null) =>
        StartAsync(task, measureOnly: false, progress, backgroundPriority, ct, pause: pause);

    /// <summary>
    /// The one way in for the elevated helper. Runs only when this process holds administrator rights AND the task
    /// itself says <see cref="CustomCleanupTask.RunElevated"/>, so a copy that was never asked for elevation can
    /// not be turned into one. Every folder rule stays in force; only the "needs admin" rule is lifted.
    /// </summary>
    internal Task<CustomTaskRunResult> RunElevatedAsync(CustomCleanupTask task, CancellationToken ct, PauseGate? pause = null) =>
        StartAsync(task, measureOnly: false, progress: null, backgroundPriority: false, ct, elevatedEntry: true, pause: pause);

    private Task<CustomTaskRunResult> StartAsync(
        CustomCleanupTask task, bool measureOnly, IProgress<CleanupProgress>? progress, bool backgroundPriority,
        CancellationToken ct, bool elevatedEntry = false, PauseGate? pause = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        var snapshot = task.Copy();
        return Task.Run(() =>
        {
            // The whole run is synchronous, so the mode begins and ends on this pool thread.
            using (backgroundPriority ? BackgroundWork.Enter() : null)
                return Execute(snapshot, measureOnly, progress, elevatedEntry, pause, ct);
        }, ct);
    }

    private CustomTaskRunResult Execute(
        CustomCleanupTask task, bool measureOnly, IProgress<CleanupProgress>? progress, bool elevatedEntry, PauseGate? pause, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (elevatedEntry)
        {
            if (!ElevationService.IsElevated || !task.RunElevated)
                return Refuse(FailedKey);
        }
        else if (ElevationService.IsElevated || ElevationService.IsElevatedWorkerProcess)
        {
            return Refuse("CustomTaskRunRequiresUnelevated");
        }

        task.Normalize();
        var source = CustomCleanupPathValidator.Validate(
            task.SourceFolder, CustomPathRole.Source, task.IsFiltered, task.Action, runElevated: elevatedEntry);
        if (!source.Allowed || source.NormalizedPath is not { } sourcePath)
            return Refuse(source.ReasonKey ?? FailedKey);

        string? destinationPath = null;
        if (task.Action == CustomTaskAction.Move)
        {
            var destination = CustomCleanupPathValidator.Validate(
                task.DestinationFolder, CustomPathRole.Destination, task.IsFiltered, task.Action, sourcePath, elevatedEntry);
            if (!destination.Allowed || destination.NormalizedPath is not { } normalized)
                return Refuse(destination.ReasonKey ?? FailedKey);
            destinationPath = normalized;
        }

        using var sourcePins = FolderPins.TryOpen(sourcePath, create: false, ct);
        if (sourcePins is null)
            return Refuse(FailedKey);

        var now = DateTime.Now;
        var filter = new TaskFilter(task, now.ToUniversalTime());
        var files = new List<ListedFile>();
        var subfolders = new List<string>();
        if (!ListMatches(sourcePath, sourcePins.FinalPath, task.IncludeSubfolders, filter, files, subfolders, ct))
            return Refuse(FailedKey);
        if (measureOnly)
            return new(files.Count, files.Sum(file => file.Length), 0, 0, null);

        var tally = new RunTally(progress, files.Count);
        var skippedFiles = new List<ListedFile>();
        MoveTarget? retryTarget = null;
        var retryable = true;
        if (destinationPath is not null && files.Count > 0)
        {
            var destination = CustomCleanupPathValidator.Validate(
                destinationPath, CustomPathRole.Destination, task.IsFiltered, task.Action, sourcePath, elevatedEntry);
            if (!destination.Allowed || destination.NormalizedPath is not { } rechecked)
                return Refuse(destination.ReasonKey ?? FailedKey);
            using var destinationPins = FolderPins.TryOpen(rechecked, create: true, ct);
            if (destinationPins is null)
                return Refuse(FailedKey);

            var target = new MoveTarget(rechecked, destinationPins.FinalPath,
                string.Equals(Path.GetPathRoot(sourcePath), Path.GetPathRoot(rechecked), StringComparison.OrdinalIgnoreCase));
            retryTarget = target;
            if (task.Zip == CustomTaskZipMode.OneArchive)
            {
                // One archive is written in one go: a file it could not take is not tried again on its own.
                retryable = false;
                MoveIntoOneArchive(task, sourcePath, sourcePins.FinalPath, files, filter, target, now, tally, pause, ct);
            }
            else
            {
                RunFiles(task, sourcePins.FinalPath, files, filter, target, now, tally, pause, ct, skippedFiles);
            }
        }
        else
        {
            RunFiles(task, sourcePins.FinalPath, files, filter, target: null, now, tally, pause, ct, skippedFiles);
        }

        // Files another program held get one more try after a pause, through the very same checks.
        if (retryable && skippedFiles.Count > 0)
        {
            ct.WaitHandle.WaitOne(CleanupService.RetryDelay);
            ct.ThrowIfCancellationRequested();
            CleanupService.BeforeRetryForTest.Value?.Invoke();
            RunFiles(task, sourcePins.FinalPath, skippedFiles, filter, retryTarget, now, tally, pause, ct, retrying: true);
        }

        if (task.RemoveEmptySubfolders)
            RemoveEmptyFolders(subfolders, sourcePins.FinalPath, ct);

        tally.Complete();
        var result = tally.Result;
        logging.Info($"Custom cleanup finished. Files: {result.Files}, bytes: {result.Bytes}, skipped files: {result.SkippedFiles}, skipped bytes: {result.SkippedBytes}.");
        return result;
    }

    private CustomTaskRunResult Refuse(string reason)
    {
        logging.Info($"Custom cleanup refused ({reason}).");
        return new(0, 0, 0, 0, reason);
    }

    private void RunFiles(CustomCleanupTask task, string rootFinal, IReadOnlyList<ListedFile> files,
        TaskFilter filter, MoveTarget? target, DateTime now, RunTally tally, PauseGate? pause, CancellationToken ct,
        List<ListedFile>? skippedOut = null, bool retrying = false)
    {
        foreach (var file in files)
        {
            // Between files, so Pause takes hold within one file's worth of work and Stop leaves at once.
            pause?.Wait(ct);
            ct.ThrowIfCancellationRequested();

            // The second attempt takes the file back out of the skipped figure first; a file that is skipped again is counted again.
            if (retrying)
                tally.Unskip(file.Length);
            var skippedBefore = tally.SkippedFiles;
            var skippedBytesBefore = tally.SkippedBytes;
            try
            {
                var readData = target is { } destination && (!destination.SameDrive || task.Zip != CustomTaskZipMode.None);
                using var pinned = PinnedFile.Open(rootFinal, file.Path, readData);
                if (pinned is null)
                    tally.Skip(file.Length);
                else if (filter.Matches(file.Name, pinned.Length, pinned.LastWriteUtc))
                    ProcessFile(task, rootFinal, file, pinned, target, now, tally, ct);
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                tally.Skip(file.Length);
            }

            if (skippedOut is not null && tally.SkippedFiles > skippedBefore && skippedOut.Count < CleanupService.MaxInUsePaths)
                // The retry list keeps the length that was actually tallied, so taking it back out nets to zero
                // even when the file grew or shrank between the listing and the pin.
                skippedOut.Add(file with { Length = tally.SkippedBytes - skippedBytesBefore });

            // The second attempt is no new step: the bar already counted this file once.
            if (!retrying)
                tally.Advance(file.Name);
        }
    }

    private void ProcessFile(CustomCleanupTask task, string rootFinal, ListedFile file, PinnedFile pinned,
        MoveTarget? target, DateTime now, RunTally tally, CancellationToken ct)
    {
        if (target is { } destination)
        {
            if (task.Zip == CustomTaskZipMode.None && destination.SameDrive)
            {
                ct.ThrowIfCancellationRequested();
                RenameToFreeName(pinned.Handle, destination.Path, file.Name, zip: false, ct);
                tally.Done(pinned.Allocated);
                return;
            }

            using var output = WriteAndPublishFile(task, file, pinned, destination, now, ct);
            var removed = false;
            try
            {
                removed = DeletePinned(rootFinal, pinned, tally);
            }
            finally
            {
                // The source stayed (in use, refused, a stop): the published copy goes, or the retry and every
                // later run would copy the same file again.
                if (!removed)
                    output.RemovePublished();
            }
            return;
        }

        if (task.Action == CustomTaskAction.RecycleBin)
        {
            // The shell cannot take the verified handle. Use the same handoff as catalogue cleanup.
            pinned.Dispose();
            var check = VerifiedDelete.CheckFile(rootFinal, file.Path, out var bytes);
            if (check == VerifiedDelete.Outcome.Cleared && RecycleBinDeleter.DeleteToRecycleBin(file.Path, QuietRecycleLog, ct))
                tally.Done(bytes);
            else if (check != VerifiedDelete.Outcome.Vanished)
            {
                ct.ThrowIfCancellationRequested();
                tally.Skip(pinned.Allocated);
            }
            return;
        }

        DeletePinned(rootFinal, pinned, tally);
    }

    private static readonly LoggingService QuietRecycleLog = new(static _ => { });

    /// <summary>Test seam: a result other than null stands in for the delete of a pinned file (nothing is deleted).</summary>
    internal static readonly AsyncLocal<Func<string, VerifiedDelete.Outcome?>?> DeleteOutcomeForTest = new();

    private static bool DeletePinned(string rootFinal, PinnedFile pinned, RunTally tally)
    {
        var bytes = 0L;
        var outcome = DeleteOutcomeForTest.Value?.Invoke(pinned.Path)
            ?? VerifiedDelete.TryDeletePinnedFile(rootFinal, pinned.Path, pinned.Handle, out bytes);
        if (outcome == VerifiedDelete.Outcome.Deleted)
        {
            // The same unit on every route: what the file takes up on the drive, as the measure counted it.
            tally.Done(bytes);
            return true;
        }

        tally.Skip(pinned.Allocated);
        return false;
    }

    private static bool ListMatches(string root, string rootFinal, bool recurse, TaskFilter filter,
        List<ListedFile> files, List<string> subfolders, CancellationToken ct)
    {
        var frames = new Stack<(SafeFileHandle? Pin, IEnumerator<ListedFile> Entries, string Directory)>();
        var allocation = new AllocatedSizeLookup(maxCachedFolders: 64);
        static IEnumerator<ListedFile> OpenListing(string directory) =>
            new FileSystemEnumerable<ListedFile>(directory,
                static (ref FileSystemEntry entry) => new(entry.ToFullPath(), entry.FileName.ToString(),
                    entry.IsDirectory, entry.IsDirectory ? 0 : entry.Length, entry.LastWriteTimeUtc.UtcDateTime),
                new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }).GetEnumerator();

        void CloseListing()
        {
            var frame = frames.Pop();
            allocation.Forget(frame.Directory);
            using (frame.Pin)
                frame.Entries.Dispose();
        }

        try
        {
            frames.Push((null, OpenListing(root), root));
            // Hold each parent until its children are listed. A path swap cannot redirect a walk.
            while (frames.TryPeek(out var frame))
            {
                ct.ThrowIfCancellationRequested();
                ListedFile entry;
                bool hasEntry;
                try
                {
                    hasEntry = frame.Entries.MoveNext();
                    entry = hasEntry ? frame.Entries.Current : default;
                }
                catch (Exception ex) when (IsFileFailure(ex) && frame.Pin is not null)
                {
                    CloseListing();
                    continue;
                }
                if (!hasEntry)
                {
                    CloseListing();
                    continue;
                }

                if (CleanupSafety.IsOwnPath(entry.Path))
                    continue;
                if (!entry.IsDirectory)
                {
                    // Matched on the content length (a size filter means what the user sees in Explorer), counted
                    // by what the file takes up on the drive, the unit the delete and move routes report.
                    if (filter.Matches(entry.Name, entry.Length, entry.LastWriteUtc))
                        files.Add(entry with { Length = allocation.Allocated(entry.Path, entry.Length) });
                    continue;
                }
                if (!recurse)
                    continue;

                SafeFileHandle? pin = null;
                try
                {
                    pin = CleanupSafety.TryLockForUse(entry.Path);
                    if (pin is null || VerifiedDelete.FinalPathOf(pin) is not { } final ||
                        !VerifiedDelete.IsInsideRoot(rootFinal, final))
                        continue;
                    frames.Push((pin, OpenListing(entry.Path), entry.Path));
                    pin = null;
                    subfolders.Add(entry.Path);
                }
                catch (Exception ex) when (IsFileFailure(ex))
                {
                    // This subtree could not be opened safely.
                }
                finally
                {
                    pin?.Dispose();
                }
            }
            return true;
        }
        catch (Exception ex) when (IsFileFailure(ex))
        {
            return false;
        }
        finally
        {
            while (frames.Count > 0)
                CloseListing();
        }
    }

    private static void RemoveEmptyFolders(IEnumerable<string> subfolders, string rootFinal, CancellationToken ct)
    {
        foreach (var folder in subfolders.OrderByDescending(path => path.Count(c => c == Path.DirectorySeparatorChar)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (CleanupSafety.IsOwnPath(folder) || CleanupSafety.ContainsOwnPath(folder))
                    continue;
                var parent = Path.GetDirectoryName(folder);
                using var pins = parent is null ? null : FolderPins.TryOpen(parent, create: false, ct);
                if (pins is not null)
                    VerifiedDelete.TryDeleteEmptyDirectory(rootFinal, folder);
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                // A folder that is not empty or cannot be opened stays in place.
            }
        }
    }

    private static bool IsFileFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException;

    private readonly record struct ListedFile(string Path, string Name, bool IsDirectory, long Length, DateTime LastWriteUtc);
    private readonly record struct MoveTarget(string Path, string FinalPath, bool SameDrive);

    /// <summary>All conditions of the task, combined with AND: a file matches only when it meets every condition that is set.</summary>
    private sealed class TaskFilter(CustomCleanupTask task, DateTime nowUtc)
    {
        private readonly string[] _patterns = task.NamePatterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        private readonly DateTime _cutoff = task.AgeValue is { } age
            ? nowUtc.Subtract(task.AgeUnit switch
            {
                CustomTaskAgeUnit.Minutes => TimeSpan.FromMinutes(age),
                CustomTaskAgeUnit.Hours => TimeSpan.FromHours(age),
                _ => TimeSpan.FromDays(age)
            })
            : DateTime.MaxValue;

        public bool Matches(string name, long length, DateTime? lastWriteUtc)
        {
            if (task.HasAge && !(lastWriteUtc is { } stamp && stamp > DateTime.FromFileTimeUtc(0) && stamp < _cutoff))
                return false;
            // A name condition made only of separators matches nothing, never everything.
            if (task.HasNamePatterns && !_patterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true)))
                return false;
            if (task.LargerThanBytes is { } larger && length <= larger)
                return false;
            if (task.SmallerThanBytes is { } smaller && length >= smaller)
                return false;
            return true;
        }
    }

    private sealed class RunTally(IProgress<CleanupProgress>? progress, int total)
    {
        private int _processed;
        private long _lastReport;
        private int _files;
        private long _bytes;
        private int _skippedFiles;
        private long _skippedBytes;

        public CustomTaskRunResult Result => new(_files, _bytes, _skippedFiles, _skippedBytes, null);

        public void Done(long bytes)
        {
            _files++;
            _bytes += bytes;
        }

        public int SkippedFiles => _skippedFiles;
        public long SkippedBytes => _skippedBytes;

        public void Skip(long bytes)
        {
            _skippedFiles++;
            _skippedBytes += bytes;
        }

        /// <summary>Takes one skipped file back out of the figures before its second attempt.</summary>
        public void Unskip(long bytes)
        {
            _skippedFiles = Math.Max(0, _skippedFiles - 1);
            _skippedBytes = Math.Max(0, _skippedBytes - bytes);
        }

        public void ReportArchiveEntry(string name, int attempted) => Report(name, 50.0 * attempted / total);

        public void Advance(string name, bool afterArchive = false)
        {
            _processed++;
            var fraction = _processed / (double)total;
            Report(name, afterArchive ? 50 + 50 * fraction : 100 * fraction);
        }

        private void Report(string name, double percent)
        {
            if (progress is null || (_lastReport != 0 && Environment.TickCount64-_lastReport < 50))
                return;
            _lastReport = Environment.TickCount64;
            progress.Report(new(name, percent, _bytes));
        }

        public void Complete() => progress?.Report(new(string.Empty, 100, _bytes));
    }
}
