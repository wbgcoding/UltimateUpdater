using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// What the scheduled cleanup jobs need from the unattended cleanup runner, so a test can stand in for it. The real
/// one is <c>CleanupHeadlessRunner</c>; its run gate keeps a scheduled run apart from the cleanup window.
/// </summary>
internal interface IHeadlessCleanupRunner
{
    /// <summary>Measures what the request would clean, without cleaning anything.</summary>
    Task<CleanupPreview> PreviewAsync(CleanupRunRequest request, CancellationToken cancellationToken);

    /// <summary>Cleans what the request names and says what was freed and what was left out.</summary>
    Task<CleanupRunReport> RunAsync(CleanupRunRequest request, CancellationToken cancellationToken);

    /// <summary>Measures what a custom task would do, without changing anything.</summary>
    Task<CustomTaskRunReport> PreviewCustomTaskAsync(Guid taskId, CancellationToken cancellationToken);

    /// <summary>
    /// Runs one custom task by its id. A task that needs administrator rights is run only as <paramref name="elevation"/>
    /// allows: a prompt for the user's own click, the background service's route for a scheduled run, never otherwise.
    /// </summary>
    Task<CustomTaskRunReport> RunCustomTaskAsync(
        Guid taskId, CancellationToken cancellationToken, bool backgroundPriority = true,
        CleanupElevationPolicy elevation = CleanupElevationPolicy.PromptAllowed);
}
