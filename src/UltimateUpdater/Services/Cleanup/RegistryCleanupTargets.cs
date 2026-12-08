namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Which part of the registry one row cleans. Only orphaned uninstall entries remain: App Paths, SharedDLLs,
/// ActiveX/COM and Run entries were removed as a registry cleaner's usual (and riskiest) categories, with
/// no measurable benefit. The member keeps its old number so a stale value arriving from an older
/// elevated worker never lands on it by accident; an undefined number has no roots and is refused.
/// </summary>
public enum RegistryCleanupCategory
{
    /// <summary>Uninstall entries whose own paths are gone.</summary>
    UninstallEntries = 4,
}

/// <summary>
/// One broken reference this run's scan found; enough to show the user what it is and to delete exactly
/// that value/key later, nothing broader.
/// </summary>
public sealed record RegistryFinding(
    RegistryCleanupCategory Category,
    string KeyPath,
    string? ValueName,
    string DisplayName,
    string BrokenTarget);

/// <summary>The one user-visible registry-cleanup row, alongside the file-cleanup ones in the same
/// catalogue: orphaned uninstall entries (<see cref="RegistryCleanupScanner"/> is its only scanner).</summary>
public static class RegistryCleanupCatalog
{
    /// <summary>
    /// OFF by default: a registry writer earns no default trust the way an obviously-safe temp folder
    /// does. Elevated because Uninstall entries span both HKLM and HKCU and routing the row through the
    /// elevated worker uniformly is simpler than splitting by hive; the elevated process resolves HKCU to
    /// the invoking user's own hive only while it runs as that same user: the worker compares the caller's
    /// SID with its token user and skips this row otherwise (<see cref="CleanupWorker.UserHiveMismatchReason"/>).
    /// </summary>
    public static IReadOnlyList<CleanupTarget> Build() =>
    [
        new CleanupTarget(
            "registry-orphaned-uninstall", "CleanupRegistryUninstall", "CleanupRegistryUninstallEntriesDesc",
            CleanupKind.RegistryCleanup, DefaultEnabled: false,
            RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "CleanupRegistryUninstallEntriesConsequence", NeedsElevation: true)
        {
            RegistryCategories = [RegistryCleanupCategory.UninstallEntries],
        },
    ];
}
