namespace UltimateUpdater.Services.Cleanup;

/// <summary>What a cleanup target does, so the UI can label and order it without knowing the mechanics.</summary>
public enum CleanupKind
{
    /// <summary>Delete the contents of one or more directories.</summary>
    Directories,

    /// <summary>Empty the recycle bin (shell API, not file deletion).</summary>
    RecycleBin,

    /// <summary>Hand over to Windows' own Disk Cleanup.</summary>
    DiskCleanup,

    /// <summary>Repair Windows' own files: sfc, then the DISM restore-health sequence.</summary>
    SystemRepair,

    /// <summary>Remove broken references from one registry category; see <see cref="RegistryCleanupCategory"/>.</summary>
    RegistryCleanup,

    /// <summary>
    /// Same deletion mechanics as <see cref="Directories"/>, but the directory list is DISCOVERED fresh
    /// at scan/clean time rather than fixed on the target; see <see cref="AppCacheDiscovery"/>.
    /// </summary>
    AppCacheSweep,

    /// <summary>
    /// Whole top-level folders of programs that are no longer installed; see
    /// <see cref="AppDataLeftoverDiscovery"/>. Unlike every other kind here, deletion goes through the
    /// recycle bin (<see cref="RecycleBinDeleter"/>), never a permanent delete, and the UI must offer each
    /// candidate individually with none pre-selected.
    /// </summary>
    LeftoverInstalls,

    /// <summary>
    /// Windows' own drive optimisation: defragmentation on a rotational disk, retrim on an SSD.
    /// One target PER FIXED DRIVE, built at runtime by <see cref="CleanupCatalog"/> (see
    /// <see cref="CleanupTarget.DriveLetter"/>/<see cref="CleanupTarget.MediaType"/>), never a fixed catalogue
    /// row. Frees no measurable space, same as <see cref="SystemRepair"/>.
    /// </summary>
    Defragmentation,

    /// <summary>
    /// Disconnected devices and old driver packages; see <see cref="DriverCleanupDiscovery"/>.
    /// Every row is individually selectable and none is pre-selected, the same rule as
    /// <see cref="LeftoverInstalls"/>; deletion goes through pnputil in the elevated worker, never a
    /// direct file delete.
    /// </summary>
    DriverCleanup,

    /// <summary>
    /// Folders pip itself leaves behind under a "~"-prefixed name after an install got interrupted
    /// mid-rename; see <see cref="PythonCleanupDiscovery.DiscoverPipLeftovers"/>. Shown as an ordinary
    /// detail list (one row per folder, all pre-selected) and hard-deleted, the same shape as
    /// <see cref="AppCacheSweep"/>, just discovered through
    /// <see cref="UltimateUpdater.Services.Sources.PackageManagers.PythonInterpreters"/> instead of a
    /// filesystem walk under LOCALAPPDATA.
    /// </summary>
    PipInstallLeftovers,

    /// <summary>
    /// Installed Python interpreters superseded by a newer one of the same architecture; see
    /// <see cref="PythonCleanupDiscovery.DiscoverOldVersions"/>. Every row is individually selectable and
    /// none is pre-selected, the same rule as <see cref="DriverCleanup"/>; removal runs the interpreter's
    /// own registered uninstaller in the elevated worker (see <see cref="PythonVersionCleanupExecutor"/>),
    /// never a direct delete of its install folder.
    /// </summary>
    OldPythonVersions,

    /// <summary>
    /// One kind of data (cache, history, cookies, ...) of one installed browser, across its profiles; see
    /// <see cref="BrowserDataSafety"/>. Unelevated only, never while the browser runs, and only the exact files
    /// the allow-list names: passwords, bookmarks, extensions and settings are never touched.
    /// </summary>
    BrowserData,

    /// <summary>
    /// Docker's build cache: measured by <c>docker system df</c> and emptied by <c>docker builder prune --force --all</c>
    /// only, never <c>system prune</c> and never an image, container or volume. Unelevated, one row, and a
    /// stopped Docker is "not available", never started by the cleanup. See <c>CleanupService.Docker</c>.
    /// </summary>
    DockerBuildCache,

    /// <summary>
    /// Installed .NET SDKs and runtimes a newer patch of the same series has replaced; see
    /// <see cref="DotnetVersionDiscovery"/>. Every row is individually selectable and none is pre-selected. Removal runs
    /// the installation's own registered uninstaller through the uninstaller's runner (which elevates a machine-wide setup
    /// itself), never a delete of the folder; unelevated in this app, refused in the elevated worker.
    /// </summary>
    OldDotnetVersions,

    /// <summary>
    /// The system restore points but the newest, removed one by one through the restore API (never the volume shadow copy
    /// tool and never the shadow-copy classes to remove anything, which would also hit backups; they are only counted, read-only, to tell
    /// whether the used-space figure is the restore points' own). Runs in the elevated worker only; see
    /// <see cref="RestorePointTrimmer"/>.
    /// </summary>
    RestorePoints,

    /// <summary>
    /// The hibernation file (hiberfil.sys): an info row, never ticked and never counted in any total, with one button that
    /// switches hibernation off or on in the elevated worker (see <see cref="HibernationWorker"/>). It has no scan result
    /// and no clean step: the window reads <see cref="HibernationInfo"/> itself.
    /// </summary>
    HibernationInfo,

    /// <summary>
    /// A task the user wrote themselves (one folder, a file filter and an action): the whole definition travels on
    /// <see cref="CleanupTarget.CustomTask"/>, run by <c>CustomCleanupExecutor</c>. Never in the built-in catalogue, never
    /// part of an unattended run, never ticked by default.
    /// </summary>
    CustomTask,
}
