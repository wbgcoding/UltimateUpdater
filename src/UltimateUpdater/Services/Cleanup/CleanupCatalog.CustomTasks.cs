using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupCatalog
{
    /// <summary>The id of a custom task's row: the same text the profiles, the history and the store's delete use.</summary>
    public static string CustomTaskId(Guid taskId) => "custom:" + taskId.ToString("D");

    /// <summary>
    /// The row for one of the user's own tasks. Never part of <see cref="Build"/>: the elevated worker and the unattended
    /// runs build the built-in table and must not know a task of the settings file. Off by default; deleting is
    /// "considered", the recycle bin and a move are "safe". The row owns a private copy of the task.
    /// </summary>
    public static CleanupTarget CustomTaskTarget(CustomCleanupTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return new CleanupTarget(
            Id: CustomTaskId(task.Id),
            TitleKey: "CustomTaskRowTitle",
            DescriptionKey: CustomTaskText.SummaryKey(task.Filter),
            Kind: CleanupKind.CustomTask,
            DefaultEnabled: false,
            RiskLevel: task.Action == CustomTaskAction.Delete ? CleanupRiskLevel.Considered : CleanupRiskLevel.Safe,
            ConsequenceKey: CustomTaskText.ConsequenceKey(task.Action),
            NeedsElevation: task.RunElevated)
        {
            TitleArguments = [task.Name],
            CustomTask = task.Copy(),
        };
    }

    /// <summary>The rows for these tasks, in the order given.</summary>
    public static IReadOnlyList<CleanupTarget> CustomTaskTargets(IEnumerable<CustomCleanupTask> tasks) =>
        [.. tasks.Select(CustomTaskTarget)];
}
