using System.IO;

namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    private CleanupOutcome CleanDirectories(
        CleanupTarget target, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken,
        PauseGate? pause, IReadOnlyCollection<string>? excludedEntryPaths, bool recycleInsteadOfDelete = false)
    {
        long freed = 0;
        long skippedBytes = 0;
        long protectedBytes = 0;
        var deleted = 0;
        var skipped = 0;
        var protectedFiles = 0;
        var foldersKept = 0;
        string? firstFolderKept = null;
        List<string>? inUsePaths = null;
        var isAppCacheSweep = target.Kind == CleanupKind.AppCacheSweep;
        var useRecycleBin = ShouldUseRecycleBin(recycleInsteadOfDelete, target.NeedsElevation);
        var cutoff = AgeCutoffUtc(target, DateTime.UtcNow);
        var tooNew = 0;
        var excludedEntries = excludedEntryPaths is { Count: > 0 }
            ? new HashSet<string>(excludedEntryPaths, StringComparer.OrdinalIgnoreCase)
            : null;

        var directories = ResolveDirectories(target, cancellationToken)
            .Where(d => IsTargetDirectorySafe(target, d))
            // A folder with its own clean command is emptied by that command only (see
            // RunDirectoryCleanCommandsAsync); the file deleter must never touch it, whatever the age rule says.
            .Where(d => !target.CleanCommands.ContainsKey(d))
            // An AppCacheSweep row IS one whole directory (see BucketFor); deselecting it skips the
            // directory outright rather than needing a per-file check below.
            .Where(d => excludedEntries is null || !(isAppCacheSweep && excludedEntries.Contains(d)))
            .ToList();

        // One directory at a time: lock it, list it once under that lock, delete, release, then the next.
        // While its handle is open nobody can rename or delete the directory and put a junction aimed
        // elsewhere in its place, and one lock at a time keeps every other folder renamable for the apps
        // that use it. A directory that cannot be locked is skipped, never used bare. Each file is still
        // re-checked right before its delete below.
        //
        // The bar is the directory's share: (index + files done in it / files in it) / directories * 100.
        // The directory count comes from a probe that locks and releases each directory just to read its
        // identity, so two spellings of one folder (8.3 name, other casing) are one share. That keeps the
        // percentage monotonic: a later directory's file count is unknown, and a count that grew mid-run
        // would make the bar jump backward.
        var identities = new HashSet<(uint VolumeSerial, ulong FileIndex)>();
        var directoryCount = 0;
        foreach (var candidate in directories)
        {
            using var probe = CleanupSafety.TryLockForUse(candidate);
            if (probe is null || !VerifiedDelete.TryGetIdentity(probe, out var probed) || identities.Add(probed))
                directoryCount++;
        }

        directoryCount = Math.Max(1, directoryCount);
        identities.Clear();
        var directoryIndex = 0;

        foreach (var candidate in directories)
        {
            using var directoryLock = CleanupSafety.TryLockForUse(candidate);

            // The root's own final path is what every delete below is checked against; without it nothing
            // below can be proven to still lie inside this directory.
            string? rootFinalPath = null;
            var identity = default((uint VolumeSerial, ulong FileIndex));
            if (directoryLock is null
                || (rootFinalPath = VerifiedDelete.FinalPathOf(directoryLock)) is null
                || !VerifiedDelete.TryGetIdentity(directoryLock, out identity))
            {
                // Logged, not counted: the figure reports files, and this folder's files were never listed.
                logging.Warn($"Cleanup: '{candidate}' could not be locked for use; left alone.");
                directoryIndex++;
                continue;
            }

            // The same folder under another spelling was already cleaned: not skipped, just not again.
            if (!identities.Add(identity))
                continue;

            var thisDirectory = directoryIndex++;
            var directory = candidate;
            var directoryCutoff = AgeCutoffUtc(target, directory, DateTime.UtcNow);
            var excludedBelow = target.ExcludedBelow(directory);
            var files = EnumerateFileDetails(candidate, excludedBelow, cancellationToken).ToList();
            var filesDone = 0;
            var lastReport = System.Diagnostics.Stopwatch.GetTimestamp();

            foreach (var listed in files)
            {
                var file = listed.Path;

                // Between files, so Pause takes hold within one file's worth of work and Stop leaves at once.
                pause?.Wait(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                filesDone++;

                if (!CleanupSafety.IsDeletableFile(directory, file))
                    continue;

                // Deselected in the detail list; left alone, same as a file the safety
                // gate refused. AppCacheSweep never reaches here for an excluded row: its whole directory
                // was already filtered out above, before any file inside it was even enumerated.
                if (excludedEntries is not null && excludedEntries.Contains(BucketFor(directory, file, isAppCacheSweep)))
                    continue;

                long size = 0;
                try
                {
                    BeforeFileDeleteForTest.Value?.Invoke(file);
                    var outcome = DeleteVerified(rootFinalPath!, file, useRecycleBin, directoryCutoff, cancellationToken, out size);

                    if (outcome == VerifiedDelete.Outcome.Deleted)
                    {
                        freed += size;
                        deleted++;
                    }
                    else if (outcome == VerifiedDelete.Outcome.Refused)
                    {
                        logging.Warn($"Cleanup: '{file}' was not deleted (outside '{directory}' now, or refused); left alone.");
                        skipped++;
                        skippedBytes += size;
                        protectedFiles++;
                        protectedBytes += size;
                    }

                    else if (outcome == VerifiedDelete.Outcome.TooNew)
                    {
                        // Judged on the opened file, so a file rewritten since the listing is kept too.
                        tooNew++;
                    }

                    // A file that vanished meanwhile is neither deleted nor skipped: this run did nothing to it.
                }
                catch (UnauthorizedAccessException)
                {
                    // Not ours to delete, typically a system file without admin rights: kept apart from
                    // "in use" so the summary does not point at a program that holds nothing.
                    // The open failed before the size was read: the listed length stands in for it.
                    var leftBytes = size > 0 ? size : listed.Length;
                    skipped++;
                    skippedBytes += leftBytes;
                    protectedFiles++;
                    protectedBytes += leftBytes;
                }
                catch (IOException)
                {
                    // In use by another process. Expected; keep going, but its size must not be counted as
                    // freed, and the user is told how much stayed behind.
                    skipped++;
                    skippedBytes += size > 0 ? size : listed.Length;

                    // Remembered for the one second attempt at the end of the run (see RetryInUseAsync).
                    inUsePaths ??= [];
                    if (inUsePaths.Count < MaxInUsePaths)
                        inUsePaths.Add(file);
                }

                // On a clock, not a file count: about four reports a second whether the folder holds a million
                // tiny files (a count would flood the dispatcher and the pipe) or a few huge ones (a count would
                // stay silent for minutes while the freed figure sits still). The figure in each report is
                // what is gone so far.
                // The FULL path, not just the file name: the dialog states exactly what is being deleted,
                // and a bare name says nothing about which of a dozen temp folders it came from.
                if (progress is not null
                    && System.Diagnostics.Stopwatch.GetElapsedTime(lastReport) >= ProgressInterval)
                {
                    lastReport = System.Diagnostics.Stopwatch.GetTimestamp();
                    var share = (thisDirectory + filesDone / (double)Math.Max(1, files.Count)) / directoryCount * 100.0;
                    progress.Report(new CleanupProgress(file, Math.Min(100.0, share), freed));
                }
            }

            // Then the (now mostly empty) subdirectories, EVERY nested level, deepest first, each removed
            // NON-recursively: a non-recursive `Directory.Delete` only succeeds on a TRULY empty directory,
            // so anything unexpected still inside it (new content written after the file pass' snapshot, or
            // a file that pass skipped as locked/protected) makes the call fail, and that failure is the
            // safety: the directory and its new content simply stay.
            var allSubdirectories = EnumerateAllDirectories(directory, excludedBelow)
                .OrderByDescending(d => d.Count(c => c == Path.DirectorySeparatorChar));

            foreach (var subdirectory in allSubdirectories)
            {
                pause?.Wait(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                // The single-file extraction root of this app or any other running one, or our own data
                // directory when it fell back to Temp, never even attempted.
                if (CleanupSafety.IsOwnPathOutsideOwnData(subdirectory) || CleanupSafety.ContainsOwnPath(subdirectory))
                    continue;

                // Deselected in the detail list, the same check the file pass above makes. Without it a row
                // the user unticked was still taken apart whenever its subtree held only empty folders:
                // no file ever reached the exclusion check, and this pass removed the folders regardless.
                if (excludedEntries is not null
                    && excludedEntries.Contains(BucketForDirectory(directory, subdirectory, isAppCacheSweep)))
                {
                    continue;
                }

                try
                {
                    // Only the folders below the locked root: the root's own ancestry was settled by the lock.
                    if (CleanupSafety.AncestryBelowLeadsThroughLink(subdirectory, directory))
                        continue;

                    // Through a handle that is checked to lie inside the root, so a folder swapped for a
                    // junction since the listing cannot redirect this delete. A non-empty directory fails
                    // exactly like the non-recursive path delete did.
                    if (VerifiedDelete.TryDeleteEmptyDirectory(rootFinalPath!, subdirectory, directoryCutoff) == VerifiedDelete.Outcome.Refused)
                        logging.Warn($"Cleanup: '{subdirectory}' no longer lies inside '{directory}'; left alone.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Not empty (new content, a still-there deeper subdirectory that failed to delete, or a
                    // locked file) or inaccessible: it simply stays. Not counted, the figure reports files.
                    // Summed into one line below: without admin rights a system cache keeps thousands of
                    // folders, and a line each pushed the rest of the day out of the size-capped log.
                    foldersKept++;
                    firstFolderKept ??= $"'{subdirectory}': {ex.Message}";
                }
            }
        }

        var fileTally = CleanNamedFiles(target, excludedEntries, useRecycleBin, cutoff, pause, cancellationToken);
        freed += fileTally.Freed;
        deleted += fileTally.Deleted;
        skipped += fileTally.Skipped;
        skippedBytes += fileTally.SkippedBytes;
        protectedFiles += fileTally.Protected;
        protectedBytes += fileTally.ProtectedBytes;
        tooNew += fileTally.TooNew;

        if (tooNew > 0)
            logging.Info($"Cleanup: {tooNew} recent file(s) of '{target.Id}' were kept (younger than {target.MinFileAge}).");

        if (foldersKept > 0)
            logging.Info($"Cleanup: {foldersKept} folder(s) of '{target.Id}' were not removed (not empty or no access), first {firstFolderKept}");

        return new CleanupOutcome(
            freed, deleted, skipped, skippedBytes, ProtectedFiles: protectedFiles, ProtectedBytes: protectedBytes,
            InUsePaths: inUsePaths);
    }

    /// <summary>
    /// Deletes one file through the verified handle, or hands it to the recycle bin after the same check.
    /// The recycle bin path signals failure by return value, never an exception, so it needs its own success
    /// check rather than sharing the callers' catch. Both routes first prove the file still lies inside the
    /// locked root; a folder swapped for a junction since the listing would otherwise send the delete elsewhere.
    /// </summary>
    private VerifiedDelete.Outcome DeleteVerified(
        string rootFinalPath, string file, bool useRecycleBin, DateTime? cutoff, CancellationToken cancellationToken,
        out long size)
    {
        if (!useRecycleBin)
            return VerifiedDelete.TryDeleteFile(rootFinalPath, file, out size, cutoff);

        var outcome = VerifiedDelete.CheckFile(rootFinalPath, file, out size, cutoff);
        if (outcome == VerifiedDelete.Outcome.Cleared)
        {
            outcome = RecycleBinDeleter.DeleteToRecycleBin(file, logging, cancellationToken)
                ? VerifiedDelete.Outcome.Deleted
                : VerifiedDelete.Outcome.Refused;

            // A cancelled wait reads as a refusal; the user asked to stop, not to be told
            // the file is protected.
            if (outcome == VerifiedDelete.Outcome.Refused)
                cancellationToken.ThrowIfCancellationRequested();
        }

        return outcome;
    }

    /// <summary>The logical length of a file that could not be opened for the verified delete, 0 when it
    /// cannot be read either. Only the skipped figure uses it.</summary>
    private static long LengthOrZero(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private readonly record struct FileTally(
        long Freed, int Deleted, int Skipped, long SkippedBytes, int Protected, long ProtectedBytes, int TooNew);

    /// <summary>
    /// Deletes the single files a target names. Each one passes <see cref="CleanupSafety.IsSafeToDeleteFile"/>,
    /// then its parent folder is locked so the delete can be proven to lie inside it, and the delete goes
    /// through the same verified handle as every other file: a link, a swapped parent and a file younger than
    /// the age rule are all left alone.
    /// </summary>
    private FileTally CleanNamedFiles(
        CleanupTarget target, HashSet<string>? excludedEntries, bool useRecycleBin, DateTime? cutoff, PauseGate? pause,
        CancellationToken cancellationToken)
    {
        long freed = 0, skippedBytes = 0, protectedBytes = 0;
        int deleted = 0, skipped = 0, protectedFiles = 0, tooNew = 0;

        foreach (var file in target.Files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            pause?.Wait(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (!CleanupSafety.IsSafeToDeleteFile(file, out var reason))
            {
                if (File.Exists(file))
                    logging.Info($"cleanup target {target.Id} refused file: {reason} ('{file}')");
                continue;
            }

            var parent = Path.GetDirectoryName(Path.GetFullPath(file));
            if (parent is null || !CleanupSafety.IsDeletableFile(parent, file))
                continue;

            // The row of a single file is the file itself, so unticking it in the detail list leaves it be.
            if (excludedEntries is not null && excludedEntries.Contains(file))
                continue;

            using var parentLock = CleanupSafety.TryLockForUse(parent);
            string? rootFinalPath = null;
            if (parentLock is null || (rootFinalPath = VerifiedDelete.FinalPathOf(parentLock)) is null)
            {
                logging.Warn($"Cleanup: '{parent}' could not be locked for use; '{file}' left alone.");
                continue;
            }

            long size = 0;
            try
            {
                BeforeFileDeleteForTest.Value?.Invoke(file);
                var outcome = DeleteVerified(rootFinalPath, file, useRecycleBin, cutoff, cancellationToken, out size);
                if (outcome == VerifiedDelete.Outcome.Deleted)
                {
                    freed += size;
                    deleted++;
                }
                else if (outcome == VerifiedDelete.Outcome.Refused)
                {
                    logging.Warn($"Cleanup: '{file}' was not deleted (outside '{parent}' now, or refused); left alone.");
                    skipped++;
                    skippedBytes += size;
                    protectedFiles++;
                    protectedBytes += size;
                }
                else if (outcome == VerifiedDelete.Outcome.TooNew)
                {
                    tooNew++;
                }
            }
            catch (UnauthorizedAccessException)
            {
                var leftBytes = size > 0 ? size : LengthOrZero(file);
                skipped++;
                skippedBytes += leftBytes;
                protectedFiles++;
                protectedBytes += leftBytes;
            }
            catch (IOException)
            {
                skipped++;
                skippedBytes += size > 0 ? size : LengthOrZero(file);
            }
        }

        return new FileTally(freed, deleted, skipped, skippedBytes, protectedFiles, protectedBytes, tooNew);
    }

}
