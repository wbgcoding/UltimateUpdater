using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// What one second attempt at the files that were in use freed. <paramref name="ClearedSkippedFiles"/> and
/// <paramref name="ClearedSkippedBytes"/> are the part of the first pass' skipped figures that no longer
/// stays behind (the file is gone), measured the way the first pass measured it, so subtracting them keeps
/// the skipped figure honest.
/// </summary>
public readonly record struct CleanupRetryResult(
    long FreedBytes, int DeletedFiles, int ClearedSkippedFiles, long ClearedSkippedBytes)
{
    /// <summary>The first pass' outcome with this attempt's gain folded in; its in-use list is spent.</summary>
    public CleanupOutcome ApplyTo(CleanupOutcome outcome) => outcome with
    {
        FreedBytes = outcome.FreedBytes + FreedBytes,
        DeletedFiles = outcome.DeletedFiles + DeletedFiles,
        SkippedFiles = Math.Max(0, outcome.SkippedFiles - ClearedSkippedFiles),
        SkippedBytes = Math.Max(0, outcome.SkippedBytes - ClearedSkippedBytes),
        InUsePaths = null,
    };
}

public partial class CleanupService
{
    /// <summary>How many in-use paths a pass remembers for the second attempt; the rest simply stays skipped.</summary>
    internal const int MaxInUsePaths = 5000;

    /// <summary>The pause before the second attempt: long enough for a program that was finishing with a file.</summary>
    internal static TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Test seam: runs right after the pause, before the second attempt, so a test can release the file it held.</summary>
    internal static readonly AsyncLocal<Action?> BeforeRetryForTest = new();

    /// <summary>
    /// One more attempt at the files a pass found in use. Never deletes by the remembered path alone: every
    /// file goes through the same gates as the first pass (the target's folder is safe and locked, the file
    /// is inside that folder by its final path, the age rule and the detail-list exclusions hold, no link,
    /// no own data). A path under none of the target's folders is refused and changes nothing.
    /// <paramref name="pause"/> is held between two files, like in the first pass: a paused run stops deleting here too.
    /// </summary>
    public virtual Task<CleanupRetryResult> RetryInUseAsync(
        CleanupTarget target, IReadOnlyList<string> paths, CancellationToken cancellationToken,
        IReadOnlyCollection<string>? excludedEntryPaths = null, bool recycleInsteadOfDelete = false, PauseGate? pause = null) =>
        Task.Run(() => RetryInUse(target, paths, excludedEntryPaths, recycleInsteadOfDelete, pause, cancellationToken), cancellationToken);

    private CleanupRetryResult RetryInUse(
        CleanupTarget target, IReadOnlyList<string> paths, IReadOnlyCollection<string>? excludedEntryPaths,
        bool recycleInsteadOfDelete, PauseGate? pause, CancellationToken cancellationToken)
    {
        if (paths.Count == 0 || target.Kind is not (CleanupKind.Directories or CleanupKind.AppCacheSweep))
            return default;

        var isAppCacheSweep = target.Kind == CleanupKind.AppCacheSweep;
        var useRecycleBin = ShouldUseRecycleBin(recycleInsteadOfDelete, target.NeedsElevation);
        var excludedEntries = excludedEntryPaths is { Count: > 0 }
            ? new HashSet<string>(excludedEntryPaths, StringComparer.OrdinalIgnoreCase)
            : null;

        var remaining = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Take(MaxInUsePaths))
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                continue;

            remaining.Add(Path.GetFullPath(path));
        }

        long freed = 0, clearedBytes = 0;
        int deleted = 0, cleared = 0;

        var directories = ResolveDirectories(target, cancellationToken)
            .Where(d => IsTargetDirectorySafe(target, d))
            .Where(d => !target.CleanCommands.ContainsKey(d))
            .Where(d => excludedEntries is null || !(isAppCacheSweep && excludedEntries.Contains(d)));

        foreach (var directory in directories)
        {
            var prefix = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
            var inside = remaining.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (inside.Count == 0)
                continue;

            remaining.ExceptWith(inside);

            using var directoryLock = CleanupSafety.TryLockForUse(directory);
            string? rootFinalPath = null;
            if (directoryLock is null || (rootFinalPath = VerifiedDelete.FinalPathOf(directoryLock)) is null)
            {
                logging.Warn($"Cleanup: '{directory}' could not be locked for use; its files in use stay as they are.");
                continue;
            }

            var cutoff = AgeCutoffUtc(target, directory, DateTime.UtcNow);
            var excludedBelow = target.ExcludedBelow(directory);

            foreach (var file in inside)
            {
                pause?.Wait(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                if (!CleanupSafety.IsDeletableFile(directory, file)
                    || (excludedBelow.Count > 0 && IsExcluded(file, excludedBelow))
                    || (excludedEntries is not null && excludedEntries.Contains(BucketFor(directory, file, isAppCacheSweep))))
                {
                    continue;
                }

                var listedLength = LengthOrZero(file);
                try
                {
                    var outcome = DeleteVerified(rootFinalPath!, file, useRecycleBin, cutoff, cancellationToken, out var size);
                    if (outcome == VerifiedDelete.Outcome.Deleted)
                    {
                        freed += size;
                        deleted++;
                        cleared++;
                        clearedBytes += listedLength;
                    }
                    else if (outcome == VerifiedDelete.Outcome.Vanished)
                    {
                        // Gone by itself since the first pass: nothing is left behind any more, nothing was freed by us.
                        cleared++;
                        clearedBytes += listedLength;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Still in use, or not ours to delete: it stays counted as skipped.
                }
            }
        }

        if (remaining.Count > 0)
            logging.Warn($"Cleanup: {remaining.Count} remembered path(s) of '{target.Id}' lie outside its folders; left alone.");

        return new CleanupRetryResult(freed, deleted, cleared, clearedBytes);
    }

    /// <summary>The second attempt the elevated worker and a custom task make on their own after a pause:
    /// folds the gain into the outcome, or returns it unchanged when there is nothing to retry.</summary>
    internal async Task<CleanupOutcome> RetryInUseOnceAsync(
        CleanupTarget target, CleanupOutcome outcome, IReadOnlyCollection<string>? excludedEntryPaths,
        bool recycleInsteadOfDelete, CancellationToken cancellationToken, PauseGate? pause = null)
    {
        if (outcome.InUsePaths is not { Count: > 0 } paths || outcome.WasStopped)
            return outcome;

        await Task.Delay(RetryDelay, cancellationToken);
        BeforeRetryForTest.Value?.Invoke();
        var result = await RetryInUseAsync(target, paths, cancellationToken, excludedEntryPaths, recycleInsteadOfDelete, pause);
        return result.ApplyTo(outcome);
    }
}
