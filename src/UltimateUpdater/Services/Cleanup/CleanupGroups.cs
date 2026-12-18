namespace UltimateUpdater.Services.Cleanup;

/// <summary>Which section of the cleanup dialog a target's card sits under.</summary>
public enum CleanupGroupKey
{
    TempFiles,
    Caches,
    WindowsMaintenance,
    RecycleBin,
    /// <summary>Shown as "Maintenance and repair (frees no space)": DISM, sfc and drive optimisation. The member keeps its old name (saved section state and tests use it).</summary>
    SystemRepair,
    Registry,
    Drivers,
    ProgramsAndLeftovers,

    /// <summary>One row per installed browser and data kind (cache, history, cookies, sessions, form entries), all off by default.</summary>
    Browser,

    /// <summary>The app's own leftovers: its logs, crash reports, icon cache and the backups it keeps.</summary>
    UltimateUpdater,

    /// <summary>The user's own tasks (one folder, a filter, an action), all off by default.</summary>
    CustomTasks,
}

/// <summary>
/// Groups the flat <see cref="CleanupCatalog"/> for display; view-only:
/// the elevated pipe still selects by target id, one at a time, precisely as before (<see
/// cref="CleanupCommand.TargetIds"/> is untouched by this file). A fixed id→group table rather than
/// something derived from <see cref="CleanupKind"/>: several kinds (<see cref="CleanupKind.Directories"/>
/// above all) span more than one group, so the id is the only reliable key.
/// <see cref="CleanupTarget.Kind"/> IS trusted for one case: every <see cref="CleanupKind.RegistryCleanup"/>
/// target is Registry, whatever its id; <see cref="RegistryCleanupCatalog"/> builds a category per
/// registry area and this file would otherwise need updating every time one is added.
/// <c>CleanupGroupsTests</c> fails
/// loudly if <see cref="CleanupCatalog.Build"/> ever produces a target this table does not know about,
/// the same "a new entry must be reviewed, never silently miscategorised" discipline
/// <c>CleanupSafetyTests</c> already applies to the deletion gate itself.
/// </summary>
public static class CleanupGroups
{
    private static readonly Dictionary<string, CleanupGroupKey> ByTargetId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["user-temp"] = CleanupGroupKey.TempFiles,
        ["all-users-temp"] = CleanupGroupKey.TempFiles,
        ["windows-temp"] = CleanupGroupKey.TempFiles,
        ["crash-dumps"] = CleanupGroupKey.TempFiles,
        ["memory-dumps"] = CleanupGroupKey.TempFiles,

        ["thumbnail-cache"] = CleanupGroupKey.Caches,
        ["shader-cache"] = CleanupGroupKey.Caches,
        ["package-manager-cache"] = CleanupGroupKey.Caches,
        ["build-tool-cache"] = CleanupGroupKey.Caches,
        ["launcher-caches"] = CleanupGroupKey.Caches,
        ["developer-caches-extra"] = CleanupGroupKey.Caches,
        ["app-own-logs"] = CleanupGroupKey.UltimateUpdater,
        ["app-own-crash-dumps"] = CleanupGroupKey.UltimateUpdater,
        ["app-own-icon-cache"] = CleanupGroupKey.UltimateUpdater,
        ["app-own-registry-backups"] = CleanupGroupKey.UltimateUpdater,
        ["app-own-driver-backups"] = CleanupGroupKey.UltimateUpdater,
        ["app-cache-sweep"] = CleanupGroupKey.Caches,
        ["pip-install-leftovers"] = CleanupGroupKey.Caches,

        // Program folders nothing explains any more: a program's own leftovers, not a cache.
        ["leftover-programs"] = CleanupGroupKey.ProgramsAndLeftovers,

        ["windows-update-cache"] = CleanupGroupKey.WindowsMaintenance,
        ["windows-logs"] = CleanupGroupKey.WindowsMaintenance,

        // The unpacked setup files of a graphics or chipset driver installer: housekeeping of drivers, not a cache.
        ["driver-installer-leftovers"] = CleanupGroupKey.Drivers,

        ["disk-cleanup"] = CleanupGroupKey.WindowsMaintenance,
        ["windows-old"] = CleanupGroupKey.WindowsMaintenance,

        // Housekeeping of the Windows component store, so it sits with the other Windows-owned
        // maintenance targets; the card of component-cleanup also carries the read-only store analysis.
        // They still run in the repair lane (the lane is chosen by kind, never by group).
        ["component-cleanup"] = CleanupGroupKey.WindowsMaintenance,
        ["component-resetbase"] = CleanupGroupKey.WindowsMaintenance,

        ["recycle-bin"] = CleanupGroupKey.RecycleBin,

        ["system-repair-dism"] = CleanupGroupKey.SystemRepair,
        ["system-repair-sfc"] = CleanupGroupKey.SystemRepair,
    };

    /// <summary>The order groups appear in the dialog.</summary>
    public static readonly IReadOnlyList<CleanupGroupKey> Order =
    [
        CleanupGroupKey.TempFiles,
        CleanupGroupKey.Caches,
        CleanupGroupKey.Browser,
        CleanupGroupKey.WindowsMaintenance,
        CleanupGroupKey.RecycleBin,
        CleanupGroupKey.ProgramsAndLeftovers,
        CleanupGroupKey.Drivers,
        CleanupGroupKey.Registry,

        // Last: nothing in it frees space.
        CleanupGroupKey.SystemRepair,

        // The app's own data comes right before them: nothing in it is a general cache.
        CleanupGroupKey.UltimateUpdater,

        // The user's own tasks close the list: they are theirs to find, not part of the built-in order.
        CleanupGroupKey.CustomTasks,
    ];

    /// <summary>Null when nothing here knows this target's group: the caller must never guess and fall
    /// back to a default section instead (a test exists precisely so this never happens unnoticed).</summary>
    public static CleanupGroupKey? For(CleanupTarget target) => target.Kind switch
    {
        CleanupKind.RegistryCleanup => CleanupGroupKey.Registry,
        CleanupKind.DriverCleanup => CleanupGroupKey.Drivers,

        // One dynamic id per installed browser and data kind (browser:<browser>:<kind>), so by kind like the registry rows.
        CleanupKind.BrowserData => CleanupGroupKey.Browser,

        // Docker's build cache is a cache like the other developer ones; one fixed id, by kind for symmetry.
        CleanupKind.DockerBuildCache => CleanupGroupKey.Caches,

        // An installed program (and its removal), so it sits with the program leftovers.
        CleanupKind.OldPythonVersions or CleanupKind.OldDotnetVersions => CleanupGroupKey.ProgramsAndLeftovers,

        // Windows' own restore points, so with the other Windows-owned maintenance rows.
        CleanupKind.RestorePoints => CleanupGroupKey.WindowsMaintenance,

        // The hibernation file belongs to Windows itself, so it sits with the other Windows-owned rows.
        CleanupKind.HibernationInfo => CleanupGroupKey.WindowsMaintenance,

        // One dynamic id per fixed drive, same reason RegistryCleanup is trusted by kind above
        // rather than by id; it frees no space, so it sits with the repair steps.
        CleanupKind.Defragmentation => CleanupGroupKey.SystemRepair,

        CleanupKind.CustomTask => CleanupGroupKey.CustomTasks,

        _ => ByTargetId.GetValueOrDefault(target.Id),
    };

    public static string TitleKey(CleanupGroupKey key) => key switch
    {
        CleanupGroupKey.TempFiles => "CleanupGroupTempFiles",
        CleanupGroupKey.Caches => "CleanupGroupCaches",
        CleanupGroupKey.WindowsMaintenance => "CleanupGroupWindowsMaintenance",
        CleanupGroupKey.RecycleBin => "CleanupGroupRecycleBin",
        CleanupGroupKey.SystemRepair => "CleanupGroupSystemRepair",
        CleanupGroupKey.Registry => "CleanupGroupRegistry",
        CleanupGroupKey.Drivers => "CleanupGroupDrivers",
        CleanupGroupKey.ProgramsAndLeftovers => "CleanupGroupProgramsAndLeftovers",
        CleanupGroupKey.Browser => "CleanupGroupBrowser",
        CleanupGroupKey.CustomTasks => "CleanupGroupCustomTasks",
        CleanupGroupKey.UltimateUpdater => "CleanupGroupUltimateUpdater",
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };
}
