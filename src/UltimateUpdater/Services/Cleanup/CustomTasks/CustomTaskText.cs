using System.Globalization;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

/// <summary>The words a custom task is described with (its row, the confirmation, the editor), built from the task alone.</summary>
internal static class CustomTaskText
{
    internal static string SummaryKey(CustomTaskFilterKind filter) => filter switch
    {
        CustomTaskFilterKind.OlderThan => "CustomTaskSummaryOlder",
        CustomTaskFilterKind.NamePattern => "CustomTaskSummaryPattern",
        CustomTaskFilterKind.LargerThan => "CustomTaskSummaryLarger",
        CustomTaskFilterKind.SmallerThan => "CustomTaskSummarySmaller",
        _ => "CustomTaskSummaryAll",
    };

    internal static string ConsequenceKey(CustomTaskAction action) => action switch
    {
        CustomTaskAction.Delete => "CustomTaskConsequenceDelete",
        CustomTaskAction.Move => "CustomTaskConsequenceMove",
        _ => "CustomTaskConsequenceRecycle",
    };

    /// <summary>"30 days", in the unit the task was written with.</summary>
    internal static string AgeText(CustomCleanupTask task)
    {
        var unitKey = task.AgeUnit switch
        {
            CustomTaskAgeUnit.Minutes => "CustomTaskUnitMinutes",
            CustomTaskAgeUnit.Hours => "CustomTaskUnitHours",
            _ => "CustomTaskUnitDays",
        };
        return string.Format(CultureInfo.CurrentCulture, "{0} {1}", task.AgeValue, LocalizationService.Instance[unitKey]);
    }

    /// <summary>What happens to the files: "deleted", "to the recycle bin", "moved to D:\Old", "zipped to D:\Old".</summary>
    internal static string ActionText(CustomCleanupTask task)
    {
        var loc = LocalizationService.Instance;
        return task.Action switch
        {
            CustomTaskAction.Delete => loc["CustomTaskActionDeleteShort"],
            CustomTaskAction.Move => string.Format(CultureInfo.CurrentCulture,
                loc[task.Zip == CustomTaskZipMode.None ? "CustomTaskActionMoveShort" : "CustomTaskActionZipShort"],
                task.DestinationFolder ?? string.Empty),
            _ => loc["CustomTaskActionRecycleShort"],
        };
    }

    /// <summary>One line: folder, which files, what happens. Same wording on the row and in the confirmation.</summary>
    internal static string Summary(CustomCleanupTask task)
    {
        var format = LocalizationService.Instance[SummaryKey(task.Filter)];
        var action = ActionText(task);
        return task.Filter switch
        {
            CustomTaskFilterKind.OlderThan => string.Format(CultureInfo.CurrentCulture, format, task.SourceFolder, AgeText(task), action),
            CustomTaskFilterKind.NamePattern => string.Format(CultureInfo.CurrentCulture, format, task.SourceFolder, task.NamePatterns, action),
            CustomTaskFilterKind.LargerThan or CustomTaskFilterKind.SmallerThan =>
                string.Format(CultureInfo.CurrentCulture, format, task.SourceFolder, ByteSize.Format(task.SizeBytes), action),
            _ => string.Format(CultureInfo.CurrentCulture, format, task.SourceFolder, action),
        };
    }
}
