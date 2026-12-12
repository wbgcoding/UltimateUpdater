using System.Collections.Concurrent;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

public partial class CleanupViewModel
{
    /// <summary>A target that ended with files another program held, with the selection its pass used, so the second attempt honours the same exclusions.</summary>
    private sealed record RetryCandidate(CleanupItemViewModel Item, RunItemSelection Selection, IReadOnlyList<string> Paths);

    /// <summary>Filled by the local passes while the lanes run, emptied by the second attempt at the end. Elevated rows never land here: the worker retries on its own side.</summary>
    private readonly ConcurrentBag<RetryCandidate> _retryCandidates = [];

    private void RememberInUseFiles(CleanupItemViewModel item, RunItemSelection selection, CleanupOutcome outcome)
    {
        if (outcome.InUsePaths is { Count: > 0 } paths && !outcome.WasStopped)
            _retryCandidates.Add(new RetryCandidate(item, selection, paths));
    }

    /// <summary>
    /// After every lane has finished and before the finished state: the files that were in use get one more try after a short pause, through the same checks as the first pass. A file that goes now moves from "skipped" to "freed"; one still held stays skipped, exactly as before.
    /// </summary>
    private async Task RetryLockedFilesAsync(CancellationToken cancellationToken)
    {
        var candidates = _retryCandidates.ToArray();
        _retryCandidates.Clear();
        if (candidates.Length == 0)
            return;

        CurrentItemText = Loc["CleanupRetryingLocked"];
        await Task.Delay(CleanupService.RetryDelay, cancellationToken);
        CleanupService.BeforeRetryForTest.Value?.Invoke();

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await _service.RetryInUseAsync(
                    candidate.Item.Target, candidate.Paths, cancellationToken, candidate.Selection.ExcludedPaths,
                    _recycleInsteadOfDeleteForRun, _pause);

                FreedBytes += result.FreedBytes;
                SkippedFiles = Math.Max(0, SkippedFiles - result.ClearedSkippedFiles);
                SkippedBytes = Math.Max(0, SkippedBytes - result.ClearedSkippedBytes);
                candidate.Item.FreedBytes += result.FreedBytes;
                candidate.Item.SkippedBytes = Math.Max(0, candidate.Item.SkippedBytes - result.ClearedSkippedBytes);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // The first pass' figures stand; a failed second attempt only means nothing more was freed.
                _logging.Warn($"Cleanup: the second attempt at the files of '{candidate.Item.Target.Id}' failed: {ex.Message}");
            }
        }
    }
}
