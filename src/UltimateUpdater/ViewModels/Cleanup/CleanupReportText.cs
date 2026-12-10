using System.Globalization;
using System.Text;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One cleanup run as plain text for the clipboard: when, what it freed, what the system drive really
/// gained, then one line per area. The text is the user's own, so it carries what the areas show and nothing
/// more.</summary>
public static class CleanupReportText
{
    /// <param name="entry">The recorded run.</param>
    /// <param name="loc">The language the text is written in.</param>
    /// <param name="systemDriveCaption">"C:"; null reads the system drive (tests pass one so no snapshot
    /// depends on the host).</param>
    public static string Build(CleanupHistoryEntry entry, LocalizationService loc, string? systemDriveCaption = null)
    {
        var text = new StringBuilder();

        var head = string.Join(
            LabelValue.ListSeparator,
            new[]
            {
                CleanupHistoryRowViewModel.FormatWhen(entry.Timestamp),
                string.Format(loc["CleanupHistoryFreed"], ByteSize.Format(entry.FreedBytes)),
                entry.Stopped ? loc["CleanupStateStopped"] : null,
            }.Where(part => part is not null));
        text.AppendLine(head);

        if (entry.FreeBefore is { } before && entry.FreeAfter is { } after)
        {
            var caption = systemDriveCaption ?? SystemDriveCaption();
            var gain = after - before;
            text.AppendLine(gain > 0
                ? string.Format(loc["CleanupRealGain"], caption, ByteSize.Format(after), ByteSize.Format(gain))
                : string.Format(loc["CleanupRealGainNegative"], caption, ByteSize.Format(after)));
        }

        var date = entry.Timestamp.LocalDateTime.ToString(
            CultureInfo.CurrentUICulture.DateTimeFormat.ShortDatePattern, CultureInfo.CurrentUICulture);
        var areas = new CleanupHistoryRowViewModel(entry).Areas;
        if (areas.Count > 0)
            text.AppendLine();

        foreach (var area in areas)
            text.AppendLine($"{area.Title}: {AreaText(area, loc, date)}");

        return text.ToString().TrimEnd();
    }

    private static string AreaText(CleanupHistoryAreaViewModel area, LocalizationService loc, string date)
    {
        var source = area.Area;

        if (source.NotDone)
        {
            return source.FreedBytes > 0
                ? string.Join(LabelValue.ListSeparator, area.NoteText, area.FreedText)
                : area.NoteText;
        }

        if (source.RepairResult is { } result)
        {
            var key = result switch
            {
                RepairResult.Repaired => "CleanupHistoryRepairRepaired",
                RepairResult.ProblemsFound => "CleanupHistoryRepairProblems",
                _ => "CleanupHistoryRepairOk",
            };
            return string.Format(loc[key], date);
        }

        return area.HasSkipped
            ? string.Join(LabelValue.ListSeparator, area.FreedText, area.SkippedText)
            : area.FreedText;
    }

    private static string SystemDriveCaption() =>
        (CleanupDriveSpace.Normalize(CleanupDriveSpace.SystemRoot()) ?? "C:\\").TrimEnd('\\');
}
