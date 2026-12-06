using System.Diagnostics;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.ViewModels.Cleanup;

// A custom task started by its id: the way the Automatic timer reaches one task without the window.
public sealed partial class CleanupHeadlessRunner
{
    /// <summary>
    /// Runs one custom task. Answers <see cref="CleanupRunOutcome.ProfileNotFound"/> for an id the store does not
    /// know and <see cref="CleanupRunOutcome.Busy"/> when another cleanup holds the run gate; nothing is touched
    /// in either case. A run that did something is written to the cleanup history (origin <c>task:&lt;id&gt;</c>);
    /// a run that found nothing to do is not, so empty timer runs never push real entries out of the history.
    /// Never throws for a failed run: that is <see cref="CleanupRunOutcome.Failed"/> with the cause in the log.
    /// </summary>
    public async Task<CustomTaskRunReport> RunCustomTaskAsync(
        Guid taskId, CancellationToken cancellationToken, bool backgroundPriority = true)
    {
        var clock = Stopwatch.StartNew();
        if (tasks.Find(taskId) is not { } task)
        {
            logging.Warn($"Custom task run not started: no task '{taskId}'.");
            return CustomReport(CleanupRunOutcome.ProfileNotFound, taskId, null, clock);
        }

        var origin = "task:" + taskId;
        var lease = CleanupRunGate.TryEnter("headless:" + origin);
        if (lease is null)
        {
            logging.Info($"Custom task run ({origin}) not started: another cleanup is running ({CleanupRunGate.Owner}).");
            return CustomReport(CleanupRunOutcome.Busy, taskId, null, clock);
        }

        using (lease)
        {
            try
            {
                var result = await executor.RunAsync(task, progress: null, cancellationToken, backgroundPriority);
                var report = CustomReport(CustomOutcome(result), taskId, result, clock);
                if (result.RefusedReasonKey is null && (result.Files > 0 || result.SkippedFiles > 0))
                    RecordCustomRun(task, result, origin);
                return report;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return CustomReport(CleanupRunOutcome.Stopped, taskId, null, clock);
            }
            catch (Exception ex)
            {
                logging.Error($"Custom task run ({origin}) failed.", ex);
                return CustomReport(CleanupRunOutcome.Failed, taskId, null, clock);
            }
        }
    }

    /// <summary>Measures what <see cref="RunCustomTaskAsync"/> would do for the task, without changing anything.</summary>
    public async Task<CustomTaskRunReport> PreviewCustomTaskAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        if (tasks.Find(taskId) is not { } task)
        {
            logging.Warn($"Custom task preview not started: no task '{taskId}'.");
            return CustomReport(CleanupRunOutcome.ProfileNotFound, taskId, null, clock);
        }

        try
        {
            var result = await executor.MeasureAsync(task, cancellationToken);
            return CustomReport(CustomOutcome(result), taskId, result, clock);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CustomReport(CleanupRunOutcome.Stopped, taskId, null, clock);
        }
        catch (Exception ex)
        {
            logging.Error($"Custom task preview ('{taskId}') failed.", ex);
            return CustomReport(CleanupRunOutcome.Failed, taskId, null, clock);
        }
    }

    private static CleanupRunOutcome CustomOutcome(CustomTaskRunResult result) =>
        result.RefusedReasonKey is not null ? CleanupRunOutcome.Failed
        : result.SkippedFiles > 0 ? CleanupRunOutcome.CompletedWithSkips
        : result.Files == 0 ? CleanupRunOutcome.NothingSelected
        : CleanupRunOutcome.Completed;

    private CustomTaskRunReport CustomReport(
        CleanupRunOutcome outcome, Guid taskId, CustomTaskRunResult? result, Stopwatch clock)
    {
        var report = new CustomTaskRunReport(
            outcome, taskId, result?.Files ?? 0, result?.Bytes ?? 0, result?.SkippedFiles ?? 0, result?.SkippedBytes ?? 0,
            result?.RefusedReasonKey, clock.Elapsed);
        logging.Info(
            $"Custom task run ({taskId}): {outcome}, {report.Files} files, {ByteSize.Format(report.Bytes)}, "
            + $"{report.SkippedFiles} skipped, {report.Duration.TotalSeconds:0.#} s.");
        return report;
    }

    private void RecordCustomRun(CustomCleanupTask task, CustomTaskRunResult result, string origin) =>
        _history.Append(new CleanupHistoryEntry
        {
            Timestamp = DateTimeOffset.Now,
            FreedBytes = result.Bytes,
            SkippedFiles = result.SkippedFiles,
            SkippedBytes = result.SkippedBytes,
            Origin = origin,
            Areas =
            [
                new CleanupHistoryArea
                {
                    Id = "custom:" + task.Id,
                    TitleKey = "CustomTaskHistoryTitle",
                    TitleArguments = [task.Name],
                    FreedBytes = result.Bytes,
                    SkippedBytes = result.SkippedBytes,
                },
            ],
        });
}
