using System.IO;

namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    /// <summary>Test seam: the folders every browser path must lie under; null means the signed-in user's own.</summary>
    internal BrowserRoots? BrowserRootsOverride { get; set; }

    /// <summary>Test seam: answers "is a process of one of these names running"; null asks the system.</summary>
    internal Func<IReadOnlyList<string>, bool>? BrowserRunningProbe { get; set; }

    /// <summary>Test seam: runs after a database cleanup's deletes are committed (see
    /// <see cref="BrowserDatabaseCleaner.Clean"/>); an exception from it must end with the database restored.</summary>
    internal Action? BrowserDatabaseAfterModified { get; set; }

    private BrowserRoots Roots => BrowserRootsOverride ?? BrowserRoots.Current();

    /// <summary>The folder a profile's data of this kind lives in, or null when the browser has none for it
    /// (Firefox without a local cache folder).</summary>
    private static string? BrowserRootFor(BrowserDataSpec spec, BrowserProfile profile) =>
        spec.Kind is BrowserDataKind.Cache or BrowserDataKind.WebsiteCache ? profile.CacheRoot : profile.DataRoot;

    /// <summary>
    /// Measures what a browser row would remove: for each profile, the allowed entries of its data kind and
    /// nothing else. One detail row per profile. Read only, so it also runs while the browser is open.
    /// </summary>
    private CleanupScanResult ScanBrowserData(CleanupTarget target, CancellationToken cancellationToken)
    {
        if (target.Browser is not { } spec)
            return new CleanupScanResult(0, 0, 0);

        long bytes = 0;
        var files = 0;
        var skipped = 0;
        var entries = new List<CleanupEntry>();

        foreach (var profile in spec.Browser.Profiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (BrowserRootFor(spec, profile) is not { } root
                || !BrowserDataSafety.IsAllowedProfileRoot(root, Roots))
            {
                continue;
            }

            long profileBytes = 0;
            var profileFiles = 0;
            var oldest = DateTimeOffset.MaxValue;
            var newest = DateTimeOffset.MinValue;

            void Count(long length, DateTime lastWriteUtc)
            {
                profileBytes += length;
                profileFiles++;
                var written = new DateTimeOffset(lastWriteUtc, TimeSpan.Zero);
                if (written < oldest)
                    oldest = written;
                if (written > newest)
                    newest = written;
            }

            foreach (var entry in BrowserDataSafety.EntriesFor(spec.Browser.Family, spec.Kind))
            {
                var path = Path.Combine(root, entry.Relative);
                if (!BrowserDataSafety.IsAllowed(path, spec.Kind, root, spec.Browser.Family, Roots))
                    continue;

                try
                {
                    if (entry.IsFolder)
                    {
                        if (!Directory.Exists(path))
                            continue;

                        foreach (var listed in EnumerateFileDetails(path, [], cancellationToken, measureAllocation: true))
                            Count(listed.Length, listed.LastWriteUtc);
                    }
                    else if (File.Exists(path))
                    {
                        var info = new FileInfo(path);
                        Count(VerifiedDelete.FreedBytesOf(path), info.LastWriteTimeUtc);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped++;
                }
            }

            foreach (var job in BrowserDataSafety.DatabaseJobsFor(spec.Browser.Family, spec.Kind))
            {
                var database = Path.Combine(root, job.Relative);
                if (!BrowserDataSafety.IsAllowedDatabase(database, spec.Kind, root, spec.Browser.Family, Roots)
                    || !File.Exists(database))
                {
                    continue;
                }

                var measured = BrowserDatabaseCleaner.Measure(database, job.Operation);
                if (measured > 0)
                    Count(measured, new FileInfo(database).LastWriteTimeUtc);
            }

            if (profileFiles == 0)
                continue;

            bytes += profileBytes;
            files += profileFiles;
            entries.Add(new CleanupEntry(
                root, profile.Name, profileBytes, profileFiles, oldest, newest,
                spec.Kind is BrowserDataKind.Cache or BrowserDataKind.WebsiteCache ? CleanupEntryType.Cache : CleanupEntryType.Other));
        }

        var (capped, omittedCount, omittedBytes) = CapEntries(entries.OrderByDescending(e => e.Bytes).ToList());
        return new CleanupScanResult(bytes, files, skipped)
        {
            Entries = capped,
            OmittedEntryCount = omittedCount,
            OmittedEntryBytes = omittedBytes,
        };
    }

    /// <summary>
    /// Removes one data kind of one browser. Refuses outright (nothing touched, <see cref="CleanupOutcome.BrowserRunning"/>)
    /// while the browser is open. Otherwise, per profile: the profile folder is locked, every allowed entry is
    /// re-checked against <see cref="BrowserDataSafety"/> and deleted through the verified handle (a file
    /// directly, a folder file by file and then its empty subfolders, the entry folder itself stays). A profile
    /// the user deselected in the detail list is skipped.
    /// </summary>
    private CleanupOutcome CleanBrowserData(
        CleanupTarget target, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken,
        PauseGate? pause, IReadOnlyCollection<string>? excludedEntryPaths)
    {
        if (target.Browser is not { } spec)
            return new CleanupOutcome(0, 0, 0);

        var running = BrowserRunningProbe ?? BrowserProcessProbe.IsRunning;
        if (running(spec.Browser.ProcessNames))
        {
            logging.Info($"Cleanup: '{target.Id}' not run, {spec.Browser.DisplayName} is open.");
            return new CleanupOutcome(0, 0, 0, BrowserRunning: true);
        }

        var excluded = excludedEntryPaths is { Count: > 0 }
            ? new HashSet<string>(excludedEntryPaths, StringComparer.OrdinalIgnoreCase)
            : null;
        var tally = new BrowserTally();
        var openedMeanwhile = false;

        foreach (var profile in spec.Browser.Profiles)
        {
            pause?.Wait(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // A paused or long run can outlast the first check: ask again before every profile.
            if (running(spec.Browser.ProcessNames))
            {
                logging.Info($"Cleanup: '{target.Id}' stopped, {spec.Browser.DisplayName} was opened meanwhile.");
                openedMeanwhile = true;
                break;
            }

            if (BrowserRootFor(spec, profile) is not { } root
                || (excluded is not null && excluded.Contains(root))
                || !BrowserDataSafety.IsAllowedProfileRoot(root, Roots))
            {
                continue;
            }

            using var rootLock = CleanupSafety.TryLockForUse(root, allowEntriesToBeAdded: true);
            if (rootLock is null || VerifiedDelete.FinalPathOf(rootLock) is not { } rootFinalPath)
            {
                logging.Warn($"Cleanup: browser folder '{root}' could not be locked for use; left alone.");
                continue;
            }

            foreach (var entry in BrowserDataSafety.EntriesFor(spec.Browser.Family, spec.Kind))
            {
                var path = Path.Combine(root, entry.Relative);
                if (!BrowserDataSafety.IsAllowed(path, spec.Kind, root, spec.Browser.Family, Roots))
                    continue;

                if (entry.IsFolder)
                {
                    CleanBrowserFolder(
                        path, tally, progress, cancellationToken, pause,
                        () => running(spec.Browser.ProcessNames), $"Cleanup: '{target.Id}' stopped, {spec.Browser.DisplayName} was opened during a pause.");
                    if (tally.OpenedMeanwhile)
                        break;
                }
                else
                {
                    // A file entry gets the same look as a folder file: a pause may have outlasted the browser being closed.
                    if (pause?.WaitReportingPause(cancellationToken) == true && running(spec.Browser.ProcessNames))
                    {
                        logging.Info($"Cleanup: '{target.Id}' stopped, {spec.Browser.DisplayName} was opened during a pause.");
                        tally.OpenedMeanwhile = true;
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    DeleteBrowserFile(rootFinalPath, path, tally);
                }

                progress?.Report(new CleanupProgress(path, 0, tally.Freed));
            }

            if (!tally.OpenedMeanwhile)
                CleanBrowserDatabases(target, spec, root, tally, progress, cancellationToken, pause, running);

            if (tally.OpenedMeanwhile)
            {
                openedMeanwhile = true;
                break;
            }
        }

        return new CleanupOutcome(
            tally.Freed, tally.Deleted, tally.Skipped, tally.SkippedBytes,
            ProtectedFiles: tally.Protected, ProtectedBytes: tally.ProtectedBytes,
            BrowserRunning: openedMeanwhile && tally.Deleted == 0);
    }

    /// <summary>
    /// Runs the database jobs of the row's data kind in one profile: each only when the exact file passes the
    /// database gate and the browser is still closed (asked again, a pause may have outlasted that). The outcome is
    /// counted like a file: a cleaned database is one deleted item with the bytes it gave back, anything else
    /// (unrecognised file, an error that was rolled back) is skipped.
    /// </summary>
    private void CleanBrowserDatabases(
        CleanupTarget target, BrowserDataSpec spec, string root, BrowserTally tally,
        IProgress<CleanupProgress>? progress, CancellationToken cancellationToken, PauseGate? pause,
        Func<IReadOnlyList<string>, bool> running)
    {
        foreach (var job in BrowserDataSafety.DatabaseJobsFor(spec.Browser.Family, spec.Kind))
        {
            var database = Path.Combine(root, job.Relative);
            if (!BrowserDataSafety.IsAllowedDatabase(database, spec.Kind, root, spec.Browser.Family, Roots)
                || !File.Exists(database))
            {
                continue;
            }

            pause?.WaitReportingPause(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (running(spec.Browser.ProcessNames))
            {
                logging.Info($"Cleanup: '{target.Id}' stopped, {spec.Browser.DisplayName} was opened meanwhile.");
                tally.OpenedMeanwhile = true;
                return;
            }

            var estimate = BrowserDatabaseCleaner.Measure(database, job.Operation);
            var result = BrowserDatabaseCleaner.Clean(
                database, job.Operation, message => logging.Warn($"Cleanup: {message}"), BrowserDatabaseAfterModified);
            switch (result.Status)
            {
                case BrowserDatabaseStatus.Cleaned:
                    tally.Freed += result.FreedBytes;
                    tally.Deleted++;
                    break;
                case BrowserDatabaseStatus.NothingToRemove:
                    break;
                default:
                    tally.Skipped++;
                    tally.SkippedBytes += estimate;
                    break;
            }

            progress?.Report(new CleanupProgress(database, 0, tally.Freed));
        }
    }

    private sealed class BrowserTally
    {
        public long Freed;
        public int Deleted;
        public int Skipped;
        public long SkippedBytes;
        public int Protected;
        public long ProtectedBytes;

        /// <summary>The browser was found open again after a pause: the profile in hand is left as it is.</summary>
        public bool OpenedMeanwhile;
    }

    /// <summary>Deletes one allowed file, proven to lie inside the locked folder it sits below.</summary>
    private void DeleteBrowserFile(string rootFinalPath, string file, BrowserTally tally)
    {
        long size = 0;
        try
        {
            switch (VerifiedDelete.TryDeleteFile(rootFinalPath, file, out size))
            {
                case VerifiedDelete.Outcome.Deleted:
                    tally.Freed += size;
                    tally.Deleted++;
                    break;
                case VerifiedDelete.Outcome.Refused:
                    logging.Warn($"Cleanup: browser file '{file}' was refused (a link, or outside its folder); left alone.");
                    tally.Skipped++;
                    tally.SkippedBytes += size;
                    tally.Protected++;
                    tally.ProtectedBytes += size;
                    break;
            }
        }
        catch (UnauthorizedAccessException)
        {
            var left = size > 0 ? size : LengthOrZero(file);
            tally.Skipped++;
            tally.SkippedBytes += left;
            tally.Protected++;
            tally.ProtectedBytes += left;
        }
        catch (IOException)
        {
            // Opened by the browser after the running check: kept, and reported as skipped.
            tally.Skipped++;
            tally.SkippedBytes += size > 0 ? size : LengthOrZero(file);
        }
    }

    /// <summary>Empties one allowed folder: lock it, delete its files through the locked folder's final path,
    /// then its empty subfolders deepest first. The folder itself is kept.</summary>
    private void CleanBrowserFolder(
        string folder, BrowserTally tally, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken,
        PauseGate? pause, Func<bool> browserIsOpen, string openedMessage)
    {
        if (!Directory.Exists(folder))
            return;

        using var folderLock = CleanupSafety.TryLockForUse(folder, allowEntriesToBeAdded: true);
        if (folderLock is null || VerifiedDelete.FinalPathOf(folderLock) is not { } folderFinalPath)
        {
            logging.Warn($"Cleanup: browser folder '{folder}' could not be locked for use; left alone.");
            return;
        }

        var lastReport = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var listed in EnumerateFileDetails(folder, [], cancellationToken).ToList())
        {
            // The user may have opened the browser while the run was paused: look again before the next delete.
            if (pause?.WaitReportingPause(cancellationToken) == true && browserIsOpen())
            {
                logging.Info(openedMessage);
                tally.OpenedMeanwhile = true;
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            DeleteBrowserFile(folderFinalPath, listed.Path, tally);

            if (progress is not null && System.Diagnostics.Stopwatch.GetElapsedTime(lastReport) >= ProgressInterval)
            {
                lastReport = System.Diagnostics.Stopwatch.GetTimestamp();
                progress.Report(new CleanupProgress(listed.Path, 0, tally.Freed));
            }
        }

        foreach (var subdirectory in EnumerateAllDirectories(folder, [])
                     .OrderByDescending(d => d.Count(c => c == Path.DirectorySeparatorChar)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (CleanupSafety.AncestryBelowLeadsThroughLink(subdirectory, folder))
                    continue;

                VerifiedDelete.TryDeleteEmptyDirectory(folderFinalPath, subdirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not empty (a file stayed behind) or not ours: it simply stays.
            }
        }
    }
}
