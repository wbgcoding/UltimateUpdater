namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Which cleanup areas an unattended run may touch. An area that needs a person to look at what it would remove
/// (anything red, and the ones that show a list to choose from) is never run without one, whatever profile or
/// id list asked for it.
/// </summary>
public static class CleanupHeadlessRules
{
    /// <summary>False for a red area and for leftover installs, driver cleanup, old Python and .NET versions, older restore points, registry cleanup and the hibernation switch.</summary>
    public static bool AllowsUnattended(CleanupTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        return target.RiskLevel != CleanupRiskLevel.Risky
            && target.Kind is not (CleanupKind.LeftoverInstalls or CleanupKind.DriverCleanup
                or CleanupKind.OldPythonVersions or CleanupKind.OldDotnetVersions or CleanupKind.RestorePoints
                or CleanupKind.RegistryCleanup
                or CleanupKind.HibernationInfo);
    }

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
