using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

/// <summary>
/// Sends one custom task to a helper of its own: a short-lived elevated process that the run starts, which always
/// raises the Windows prompt and never borrows a helper that is already running (a task from the settings file must
/// not ride on consent given for something else). The helper checks the folders again and runs the task; nothing is
/// touched in this process. Shared by the headless runner and the cleanup window.
/// </summary>
internal static class CustomTaskElevatedRunner
{
    /// <summary>Resource key of the reason for a task with administrator rights that the user did not allow.</summary>
    internal const string AdminDeclinedReasonKey = "CustomTaskAdminDeclined";

    private static readonly JsonSerializerOptions WireJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <param name="hostAvailable">False when this context has no way to elevate at all (the shared helper is only the capability check).</param>
    /// <param name="handle">Lets the window hold and stop the run on the helper's side (Pause is relayed to the worker's gate).</param>
    /// <param name="dedicatedHost">Makes the one-run helper; null makes a plain one.</param>
    /// <remarks>A prompt turned down, or a helper that does not start, is <see cref="AdminDeclinedReasonKey"/> and nothing has been touched.</remarks>
    internal static async Task<CustomTaskRunResult> RunAsync(
        CustomCleanupTask task, bool hostAvailable, Func<ElevatedHost>? dedicatedHost, LoggingService logging,
        CancellationToken cancellationToken, bool backgroundPriority, CleanupElevationPolicy elevation,
        ElevatedJobHandle? handle = null)
    {
        var declined = new CustomTaskRunResult(0, 0, 0, 0, AdminDeclinedReasonKey);
        if (!hostAvailable || elevation is not (CleanupElevationPolicy.PromptAllowed or CleanupElevationPolicy.ServiceOnly))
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
            exclusive: true, handle: handle, background: backgroundPriority);
        if (result is not null)
            return new(result.TaskFiles, result.TaskBytes, result.TaskSkippedFiles, result.TaskSkippedBytes, result.Error);

        cancellationToken.ThrowIfCancellationRequested();
        return !ok && !sawLine ? declined : new(0, 0, 0, 0, "CleanupTargetFailed");
    }
}
