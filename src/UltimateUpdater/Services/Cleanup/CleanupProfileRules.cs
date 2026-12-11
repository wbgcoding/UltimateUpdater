namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The two built-in cleanup profiles as rules over the catalogue, so a new area is sorted in without anyone
/// editing a list. Standard is the normal safe preset: nothing that repairs, optimises or touches the
/// component store, nothing yellow or red. Thorough is Standard plus the maintenance rows: TRIM on every SSD,
/// the component store cleanup, DISM and sfc. ResetBase (red) is in neither.
/// </summary>
public static class CleanupProfileRules
{
    /// <summary>A row Standard ticks: on by default, safe, and not a repair, drive optimisation or component store row.</summary>
    public static bool InStandard(CleanupTarget t) =>
        t.DefaultEnabled
        && t.RiskLevel == CleanupRiskLevel.Safe
        && t.Kind is not (CleanupKind.SystemRepair or CleanupKind.Defragmentation)
        && !t.Id.StartsWith("component-", StringComparison.Ordinal);

    /// <summary>A row Thorough ticks: Standard, plus component cleanup, DISM, sfc and the drive rows of SSDs.</summary>
    public static bool InThorough(CleanupTarget t) =>
        InStandard(t)
        || t.Id is "component-cleanup" or "system-repair-dism" or "system-repair-sfc"
        || (t.Kind == CleanupKind.Defragmentation && t.MediaType == DriveMediaType.Ssd);

    /// <summary>
    /// The target ids a profile ticks over this catalogue. A built-in id applies its rule to every row; a user
    /// profile ticks exactly the ids whose value is true AND that exist in the catalogue (unknown ids are
    /// ignored, a row the profile does not know stays off). A row reserved for a click on that very row (see
    /// <see cref="CleanupHeadlessRules.AllowsBulkSelection"/>: older restore points, drive optimisation, a custom
    /// task, personal browser data, red rows) is never ticked by a profile, whatever the saved selection says.
    /// Never throws: an id that is neither built in nor
    /// backed by <paramref name="userProfile"/> gives the Standard set, and the caller logs that.
    /// </summary>
    public static IReadOnlySet<string> Resolve(
        string profileId, IReadOnlyList<CleanupTarget> catalog, CleanupProfile? userProfile)
    {
        Func<CleanupTarget, bool> rule;
        if (string.Equals(profileId, CleanupProfileIds.Thorough, StringComparison.Ordinal))
            rule = InThorough;
        else if (string.Equals(profileId, CleanupProfileIds.Standard, StringComparison.Ordinal) || userProfile is null)
            rule = InStandard;
        else
        {
            var selection = userProfile.Selection ?? [];
            return catalog
                .Where(t => CleanupHeadlessRules.AllowsBulkSelection(t) && selection.TryGetValue(t.Id, out var ticked) && ticked)
                .Select(t => t.Id)
                .ToHashSet(StringComparer.Ordinal);
        }

        return catalog.Where(rule).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
    }
}
