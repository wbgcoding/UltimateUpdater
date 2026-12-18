namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Which cleanup areas an unattended run may touch. An area that needs a person to look at what it would remove
/// (anything red, and the ones that show a list to choose from) is never run without one, whatever profile or
/// id list asked for it.
/// </summary>
public static class CleanupHeadlessRules
{
    /// <summary>False for a red area and for leftover installs, driver cleanup, old Python and .NET versions, older restore points, registry cleanup, the hibernation switch, a custom task (it has its own timers) and every browser row that holds more than a cache (cookies, history, sessions, form data).</summary>
    public static bool AllowsUnattended(CleanupTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        return target.RiskLevel != CleanupRiskLevel.Risky
            && !IsPersonalBrowserData(target)
            && target.Kind is not (CleanupKind.LeftoverInstalls or CleanupKind.DriverCleanup
                or CleanupKind.OldPythonVersions or CleanupKind.OldDotnetVersions or CleanupKind.RestorePoints
                or CleanupKind.RegistryCleanup
                or CleanupKind.HibernationInfo or CleanupKind.CustomTask);
    }

    /// <summary>
    /// Whether a select-all or a group header checkbox may tick the row. Drive optimisation, the hibernation switch, the
    /// older restore points, a custom task (it may delete for good) and a browser's cookies, history, sessions and form data are only ever ticked by the person
    /// on that very row, and a red row is never ticked in bulk.
    /// </summary>
    public static bool AllowsBulkSelection(CleanupTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        return target.RiskLevel != CleanupRiskLevel.Risky
            && !IsPersonalBrowserData(target)
            && target.Kind is not (CleanupKind.Defragmentation or CleanupKind.HibernationInfo or CleanupKind.RestorePoints
                or CleanupKind.CustomTask);
    }

    /// <summary>A browser row for anything but the two caches: it removes something the user keeps (logins, history, open tabs, saved entries).</summary>
    private static bool IsPersonalBrowserData(CleanupTarget target) =>
        target.Kind == CleanupKind.BrowserData
        && (target.Browser is null || target.Browser.Kind is not (BrowserDataKind.Cache or BrowserDataKind.WebsiteCache));

    /// <summary>
    /// The ids of the catalogue rows that need administrator rights AND may run unattended: the only rows the
    /// background service may be configured with or run for a worker it started (no consent prompt stands in front
    /// of that worker, so a row that needs a person to look at it, such as the older restore points, is never one).
    /// </summary>
    public static IReadOnlySet<string> UnattendedAdminRowIds(IEnumerable<CleanupTarget> catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        return catalog.Where(target => target.NeedsElevation && AllowsUnattended(target))
            .Select(target => target.Id).ToHashSet(StringComparer.Ordinal);
    }
}
