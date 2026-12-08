using System.Diagnostics;
using System.Text.Json;
using UltimateUpdater.Models;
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
    /// <paramref name="elevation"/> only matters for a task that runs elevated: <see cref="CleanupElevationPolicy.PromptAllowed"/>
    /// raises the Windows prompt, <see cref="CleanupElevationPolicy.ServiceOnly"/> needs the helper to have the service's route
    /// (no prompt, ever), every other value runs nothing. Never throws for a failed run: that is <see cref="CleanupRunOutcome.Failed"/> with the cause in the log.
    /// </summary>
    public async Task<CustomTaskRunReport> RunCustomTaskAsync(
        Guid taskId, CancellationToken cancellationToken, bool backgroundPriority = true,
        CleanupElevationPolicy elevation = CleanupElevationPolicy.PromptAllowed)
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
                var result = task.RunElevated
                    ? await RunOnElevatedHostAsync(task, cancellationToken, backgroundPriority, elevation)
                    : await executor.RunAsync(task, progress: null, cancellationToken, backgroundPriority);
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

    /// <summary>Resource key of the reason for a task with administrator rights that the user did not allow.</summary>
    internal const string AdminDeclinedReasonKey = "CustomTaskAdminDeclined";

    private static CleanupRunOutcome CustomOutcome(CustomTaskRunResult result) =>
        result.RefusedReasonKey == AdminDeclinedReasonKey ? CleanupRunOutcome.Stopped
        : result.RefusedReasonKey is not null ? CleanupRunOutcome.Failed
        : result.SkippedFiles > 0 ? CleanupRunOutcome.CompletedWithSkips
        : result.Files == 0 ? CleanupRunOutcome.NothingSelected
        : CleanupRunOutcome.Completed;

    /// <summary>
    /// Sends the whole task to a helper of its own: a short-lived elevated process that this run starts, which
    /// always raises the prompt and never borrows a helper that is already running (a task from the settings file
    /// must not ride on consent given for something else). The helper checks the folders again and runs it;
    /// nothing is touched here. A prompt turned down, or a helper that does not start, is
    /// <see cref="AdminDeclinedReasonKey"/> and nothing has been touched.
    /// </summary>
    private async Task<CustomTaskRunResult> RunOnElevatedHostAsync(
        CustomCleanupTask task, CancellationToken cancellationToken, bool backgroundPriority, CleanupElevationPolicy elevation)
    {
        var declined = new CustomTaskRunResult(0, 0, 0, 0, AdminDeclinedReasonKey);
        // No host at all means this context has no way to elevate (the shared one is only the capability check).
        if (elevated is null || elevation is not (CleanupElevationPolicy.PromptAllowed or CleanupElevationPolicy.ServiceOnly))
            return declined;

        await using var helper = dedicatedHost?.Invoke() ?? new ElevatedHost(logging);

        // A run nobody answers for must never reach the prompt: without the service's route it does not start.
        if (elevation == CleanupElevationPolicy.ServiceOnly && helper.ServiceRoute is null)
            return declined;

        InstallProgressMessage? result = null;
        var sawLine = false;
        bool OnLine(string line)
        {
            sawLine = true;
            InstallProgressMessage? message = null;
            try
            {
                message = JsonSerializer.Deserialize<InstallProgressMessage>(line, WireJson);
            }
            catch (JsonException)
            {
                // a malformed worker line is ignored, never fatal
            }

            switch (message?.Type)
            {
                case "done":
                    return false;
                case "log":
                    logging.Info($"worker: {message.Status}");
                    break;
                case "result":
                    result = message;
                    break;
            }

            return true;
        }

        var ok = await helper.RunAsync(CustomTaskWorker.JobKind, task.Copy(), OnLine, cancellationToken,
            exclusive: true, background: backgroundPriority);
        if (result is not null)
            return new(result.TaskFiles, result.TaskBytes, result.TaskSkippedFiles, result.TaskSkippedBytes, result.Error);

        cancellationToken.ThrowIfCancellationRequested();
        return !ok && !sawLine ? declined : new(0, 0, 0, 0, "CleanupTargetFailed");
    }

    private static readonly JsonSerializerOptions WireJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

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
