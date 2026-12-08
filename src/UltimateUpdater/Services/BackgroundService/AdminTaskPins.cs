using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// Reads which own tasks the account's protected config allows to run elevated by themselves, and the hash of the
/// definition each approval was given for. Read only: the config belongs to the administrators and a file that is not
/// trusted answers nothing. A missing config, an unreadable one or a missing entry all mean "not approved".
/// </summary>
internal sealed class AdminTaskPins(LoggingService logging, Func<ServiceConfig?>? loadConfig = null)
{
    /// <summary>The pinned definition hash (lowercase hex) of the task, or null when it is not approved to run without a prompt.</summary>
    internal string? PinnedHash(Guid taskId)
    {
        try
        {
            var config = (loadConfig ?? LoadOwnConfig)();
            var id = taskId.ToString("D");
            return config?.AdminScope.CustomTasks.FirstOrDefault(entry => string.Equals(entry.TaskId, id, StringComparison.Ordinal))?.Sha256;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logging.Warn($"Reading the approved own tasks failed, none counts as approved: {ex.Message}");
            return null;
        }
    }

    private ServiceConfig? LoadOwnConfig() =>
        new ServiceConfigStore(ServiceFolders.Default(), new ServiceLog(logging)).LoadOneReadOnly(TaskSchedulerClient.CurrentSid());
}
