using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Services.Cleanup;

// The user's own tasks: the measure and the run belong to CustomCleanupExecutor, which holds every folder rule.
public partial class CleanupService
{
    private const string CustomTaskFailedKey = "CleanupTargetFailed";

    private CustomCleanupExecutor? _customExecutor;

    private CustomCleanupExecutor CustomExecutor => _customExecutor ??= new CustomCleanupExecutor(logging);

    private async Task<CleanupScanResult> ScanCustomTaskAsync(CleanupTarget target, CancellationToken cancellationToken)
    {
        if (target.CustomTask is not { } task)
            return new CleanupScanResult(0, 0, 0);

        var result = await CustomExecutor.MeasureAsync(task, cancellationToken, BackgroundScan.Value);
        return new CleanupScanResult(result.Bytes, result.Files, result.SkippedFiles) { RefusedKey = result.RefusedReasonKey };
    }

    private async Task<CleanupOutcome> CleanCustomTaskAsync(
        CleanupTarget target, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken, PauseGate? pause)
    {
        if (target.CustomTask is not { } task)
            return CleanupOutcome.Failure();

        // A task that says it needs administrator rights is never run without them: the window sends it to the
        // helper of its own, and every other caller gets the "needs admin" answer instead of a half run.
        if (task.RunElevated)
            return CleanupOutcome.AdminRequired;

        var result = await CustomExecutor.RunAsync(task, progress, cancellationToken, pause: pause);
        return OutcomeOf(result);
    }

    /// <summary>The cleanup outcome of a finished custom task run, wherever it ran. A refusal frees nothing: a failure
    /// when the run itself broke, otherwise the reason is carried as the row's skip text.</summary>
    internal static CleanupOutcome OutcomeOf(CustomTaskRunResult result) => result.RefusedReasonKey switch
    {
        null => new CleanupOutcome(result.Bytes, result.Files, result.SkippedFiles, result.SkippedBytes),
        CustomTaskFailedKey => CleanupOutcome.Failure(),
        var reason => new CleanupOutcome(0, 0, 0) { SkipKey = reason },
    };
}
