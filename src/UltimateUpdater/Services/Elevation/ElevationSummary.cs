namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// What an elevation prompt is for, counted per job kind. Shown as one line while the consent prompt is up,
/// so the user knows what they are about to allow. Only text: it never changes what is launched.
/// </summary>
public sealed record ElevationSummary(int Installs, int Uninstalls, int CleanupTasks, int AutostartChanges)
{
    /// <summary>The summary of one admin batch of the install queue: the whole batch is one kind, an uninstall counts as such, everything else as an install.</summary>
    public static ElevationSummary ForInstallBatch(int items, Models.InstallAction action) =>
        action == Models.InstallAction.Uninstall
            ? new ElevationSummary(0, items, 0, 0)
            : new ElevationSummary(items, 0, 0, 0);

    /// <summary>True when nothing is counted; the line is not shown for it.</summary>
    public bool IsEmpty => Installs <= 0 && Uninstalls <= 0 && CleanupTasks <= 0 && AutostartChanges <= 0;

    /// <summary>The parts joined with ", ", zero parts left out ("3 installs, 1 uninstall").</summary>
    public string PartsText(Func<string, string> loc)
    {
        var parts = new List<string>(4);
        Add(parts, loc, Installs, "ElevationSummaryInstalls", "ElevationSummaryInstallsOne");
        Add(parts, loc, Uninstalls, "ElevationSummaryUninstalls", "ElevationSummaryUninstallsOne");
        Add(parts, loc, CleanupTasks, "ElevationSummaryCleanup", "ElevationSummaryCleanupOne");
        Add(parts, loc, AutostartChanges, "ElevationSummaryAutostart", "ElevationSummaryAutostartOne");
        return string.Join(", ", parts);
    }

    /// <summary>The whole line: the intro and the parts. Empty for an empty summary.</summary>
    public string LineText(Func<string, string> loc) =>
        IsEmpty ? string.Empty : $"{loc("ElevationSummaryIntro")} {PartsText(loc)}";

    private static void Add(List<string> parts, Func<string, string> loc, int count, string manyKey, string oneKey)
    {
        if (count <= 0)
            return;

        parts.Add(count == 1 ? loc(oneKey) : string.Format(loc(manyKey), count));
    }
}
