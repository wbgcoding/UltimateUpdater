using System.Globalization;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

/// <summary>The words a custom task is described with (its row, the confirmation, the editor), built from the task alone.</summary>
internal static class CustomTaskText
{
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
        return string.Format(CultureInfo.CurrentCulture, "{0} {1}", task.AgeValue ?? 0, LocalizationService.Instance[unitKey]);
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

    /// <summary>The conditions in words, all of them joined with "and": "older than 30 days and named *.pdf and bigger than 1 MB", or "everything" when none is set.</summary>
    internal static string Conditions(CustomCleanupTask task)
    {
        var loc = LocalizationService.Instance;
        var culture = CultureInfo.CurrentCulture;
        var parts = new List<string>();
        if (task.AgeValue.HasValue)
            parts.Add(string.Format(culture, loc["CustomTaskSummaryOlder"], AgeText(task)));
        if (task.HasNamePatterns)
            parts.Add(string.Format(culture, loc["CustomTaskSummaryPattern"], task.NamePatterns.Trim()));
        if (task.LargerThanBytes is { } larger)
            parts.Add(string.Format(culture, loc["CustomTaskSummaryLarger"], ByteSize.Format(larger)));
        if (task.SmallerThanBytes is { } smaller)
            parts.Add(string.Format(culture, loc["CustomTaskSummarySmaller"], ByteSize.Format(smaller)));
        return parts.Count == 0 ? loc["CustomTaskSummaryAll"] : string.Join(loc["CustomTaskSummaryAnd"], parts);
    }

    /// <summary>One line: folder, which files (every condition), what happens. Same wording on the row and in the confirmation.</summary>
    internal static string Summary(CustomCleanupTask task) =>
        string.Format(CultureInfo.CurrentCulture, LocalizationService.Instance["CustomTaskSummaryLine"],
            task.SourceFolder, Conditions(task), ActionText(task));
}
