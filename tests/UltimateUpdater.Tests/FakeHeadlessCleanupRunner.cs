using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A stand-in for the unattended cleanup runner: answers what the test sets and records each call.</summary>
internal sealed class FakeHeadlessCleanupRunner : IHeadlessCleanupRunner
{
    public CleanupPreview Preview { get; set; } = new(CleanupRunOutcome.Completed, 0, [], [], null);
    public CleanupRunReport Report { get; set; } = new(CleanupRunOutcome.Completed, 0, 0, 0, [], [], TimeSpan.Zero);
    public CustomTaskRunReport TaskPreview { get; set; } = TaskReport(CleanupRunOutcome.Completed);
    public CustomTaskRunReport TaskReportToReturn { get; set; } = TaskReport(CleanupRunOutcome.Completed);
    public List<CleanupRunRequest> Previews { get; } = [];
    public List<CleanupRunRequest> Runs { get; } = [];
    public List<Guid> TaskPreviews { get; } = [];
    public List<(Guid TaskId, bool BackgroundPriority, CleanupElevationPolicy Elevation)> TaskRuns { get; } = [];

    public static CustomTaskRunReport TaskReport(
        CleanupRunOutcome outcome, int files = 0, long bytes = 0, string? refused = null, bool measuredOnRun = false) =>
        new(outcome, Guid.Empty, files, bytes, 0, 0, refused, TimeSpan.Zero, measuredOnRun);

    public Task<CleanupPreview> PreviewAsync(CleanupRunRequest request, CancellationToken cancellationToken)
    {
        Previews.Add(request);
        return Task.FromResult(Preview);
    }

    public Task<CleanupRunReport> RunAsync(CleanupRunRequest request, CancellationToken cancellationToken)
    {
        Runs.Add(request);
        return Task.FromResult(Report);
    }

    public Task<CustomTaskRunReport> PreviewCustomTaskAsync(Guid taskId, CancellationToken cancellationToken)
    {
        TaskPreviews.Add(taskId);
        return Task.FromResult(TaskPreview);
    }

    public Task<CustomTaskRunReport> RunCustomTaskAsync(
        Guid taskId, CancellationToken cancellationToken, bool backgroundPriority = true,
        CleanupElevationPolicy elevation = CleanupElevationPolicy.PromptAllowed)
    {
        TaskRuns.Add((taskId, backgroundPriority, elevation));
        return Task.FromResult(TaskReportToReturn);
    }
}
