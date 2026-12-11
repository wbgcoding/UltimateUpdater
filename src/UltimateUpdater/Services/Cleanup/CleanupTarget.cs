namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// One external repair command. Kept as data on the target so "sfc" and "DISM" can be two separately
/// selectable rows without the service knowing either by name.
/// </summary>
public sealed record RepairStep(string Executable, string[] Arguments, string Label);

/// <summary>
/// A tool that empties one folder of a target instead of the file deleter, for a cache that must go as a
/// whole (a half-emptied entry would be linked into new work later). <paramref name="ToolName"/> is resolved
/// only through <see cref="ProcessRunner.ResolveTrusted(string)"/>; <paramref name="FallbackPath"/> is used
/// only when that finds nothing, and only if it is a plain file reached through no link.
/// </summary>
public sealed record DirectoryCleanCommand(
    string ToolName, string? FallbackPath, string[] Arguments, string Label, TimeSpan Timeout)
{
    /// <summary>True: the tool is only ever <see cref="FallbackPath"/> (a plain file reached through no link) and the
    /// trusted lookup, which reads <c>PATH</c>, is never asked. For a tool that belongs to one checked installation.</summary>
    public bool FallbackPathOnly { get; init; }

    /// <summary>Variables set for the tool on top of the inherited environment, so a value from the user's environment
    /// cannot point it at another folder.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>The argument that stands for the folder the command is run for.</summary>
    public const string FolderToken = "{folder}";

    /// <summary>The argument that stands for the folder's parent, for a tool whose option names the cache root
    /// that holds the folder (npm's <c>--cache</c> names the folder above <c>_cacache</c>).</summary>
    public const string ParentFolderToken = "{parent}";
}

/// <summary>
/// One thing the cleanup dialog can remove. Mostly a fixed, hard-coded table: most
/// paths here are never composed from anything the user or a tool supplied. The one exception is
/// <see cref="CleanupKind.AppCacheSweep"/>, whose folders ARE discovered at runtime,
/// but only ever under <c>Environment.GetFolderPath</c> roots (never a literal machine-specific path) and
/// only ever what <see cref="CleanupSafety.IsSafeToEmpty"/> itself accepts, the same final gate every
/// other target already passes through. NOTHING here, fixed or discovered, may ever point at a real user
/// folder: no Documents, no Downloads, no Pictures. Only temp/cache locations, the recycle bin, and
/// Windows' own Disk Cleanup.
/// </summary>
public sealed record CleanupTarget(
    string Id,
    string TitleKey,
    string DescriptionKey,
    CleanupKind Kind,
    bool DefaultEnabled,
    CleanupRiskLevel RiskLevel,
    string ConsequenceKey,
    bool NeedsElevation = false)
{
    /// <summary>The directories whose CONTENTS are removed. Empty for the non-file targets.</summary>
    public IReadOnlyList<string> Directories { get; init; } = [];

    /// <summary>
    /// Fixed absolute paths of single files, measured and deleted like directory content: the same path gate,
    /// no link anywhere on the path, the same age rule and the same verified delete. A file that is itself a
    /// link is never followed. Only <see cref="CleanupKind.Directories"/> reads it.
    /// </summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>
    /// Folders of <see cref="Directories"/> that are measured like any other but emptied by running a
    /// command instead of deleting file by file, keyed by the folder path (case-insensitive). Never run
    /// for a <see cref="NeedsElevation"/> row or inside the elevated worker.
    /// </summary>
    public IReadOnlyDictionary<string, DirectoryCleanCommand> CleanCommands { get; init; } =
        new Dictionary<string, DirectoryCleanCommand>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The commands a <see cref="CleanupKind.SystemRepair"/> target runs, in order.</summary>
    public IReadOnlyList<RepairStep> RepairSteps { get; init; } = [];

    /// <summary>
    /// Which registry area(s) a <see cref="CleanupKind.RegistryCleanup"/> target scans. Empty otherwise.
    /// More than one entry is the merged display: a user-visible row can cover several of the
    /// underlying scanners at once (their own detection logic is untouched, only which catalogue row
    /// shows their findings changed), while <see cref="RegistryFinding.Category"/> on each individual
    /// finding always names the ONE real scanner that produced it.
    /// </summary>
    public IReadOnlyList<RegistryCleanupCategory> RegistryCategories { get; init; } = [];

    /// <summary>
    /// Formats <see cref="CleanupTarget.TitleKey"/>'s placeholders (the per-drive defragmentation
    /// rows: drive letter, volume label). Empty for every ordinary, statically-titled target, which is what
    /// keeps <c>CleanupItemViewModel.Title</c> a plain key lookup for all of them.
    /// </summary>
    public IReadOnlyList<string> TitleArguments { get; init; } = [];

    /// <summary>The drive this target optimises, e.g. "C:" (no trailing separator). Null for every kind but
    /// <see cref="CleanupKind.Defragmentation"/>.</summary>
    public string? DriveLetter { get; init; }

    /// <summary>The drive's own storage kind, decided once when the catalogue is built (<see
    /// cref="DriveMediaTypeReader"/>); only <see cref="CleanupKind.Defragmentation"/> ever sets this away
    /// from <see cref="DriveMediaType.Unknown"/>.</summary>
    public DriveMediaType MediaType { get; init; } = DriveMediaType.Unknown;

    /// <summary>
    /// Directories that lie INSIDE <see cref="Directories"/> but belong to a different target, and are
    /// therefore left untouched by this one. Filled in by <see cref="CleanupCatalog.WithDisjointPaths"/>.
    /// Without it, "user-temp" (%TEMP%) would empty the package-manager cache's %TEMP%\chocolatey even with
    /// that target deselected, and with both selected the same bytes would be measured and freed twice.
    /// </summary>
    public IReadOnlyList<string> ExcludedDirectories { get; init; } = [];

    /// <summary>
    /// Folders below one root of <see cref="Directories"/> that only the machine's CURRENT state can name and that the
    /// run must leave alone (Maven's locally installed artifacts): asked per root at scan and clean time, never
    /// remembered from catalogue build time. Null for every target without such a rule.
    /// </summary>
    public Func<string, IReadOnlyList<string>>? KeptFolders { get; init; }

    /// <summary>The folders to leave inside <paramref name="root"/>: the fixed list plus what <see cref="KeptFolders"/> finds now.</summary>
    internal IReadOnlyList<string> ExcludedBelow(string root)
    {
        if (KeptFolders is null)
            return ExcludedDirectories;

        var kept = KeptFolders(root);
        return kept.Count == 0 ? ExcludedDirectories : [.. ExcludedDirectories, .. kept];
    }

    /// <summary>
    /// Resource keys for the WORDS a formatted description needs (e.g. "USB drive", "SSD"),
    /// kept apart from <see cref="DescriptionKey"/> itself so nothing has to guess whether a given argument
    /// is a resource key or a literal value. Empty for every ordinary, plain-lookup target.
    /// </summary>
    public IReadOnlyList<string> DescriptionWordKeys { get; init; } = [];

    /// <summary>
    /// A byte count formatted and appended as the LAST argument of <see cref="DescriptionKey"/>
    /// when <see cref="DescriptionWordKeys"/> is not empty (a drive row's size). Null for every target that
    /// does not carry one.
    /// </summary>
    public long? DescriptionBytes { get; init; }

    /// <summary>
    /// A target that finds nothing on the measured machines moves out of the default view,
    /// behind the cleanup window's own "show all categories" expander, rather than being deleted from the
    /// catalogue outright. True for everything until a two-machine measurement
    /// justifies setting one to false; each target keeps its own value.
    /// </summary>
    public bool DefaultVisible { get; init; } = true;

    /// <summary>
    /// The user's own task a <see cref="CleanupKind.CustomTask"/> target runs: a private copy taken when the row was built,
    /// so editing the store never changes a run that is under way. Null for every other target.
    /// </summary>
    public Services.Cleanup.CustomTasks.CustomCleanupTask? CustomTask { get; init; }

    /// <summary>
    /// Files younger than this are left alone by both the scan and the clean, so a running installer's
    /// extracted payload, a download in progress or another user's live temp file is never taken. A file is
    /// young when the newer of its creation and write time lies inside the window. Null keeps the old
    /// behaviour (no age rule). Only <see cref="CleanupKind.Directories"/> and
    /// <see cref="CleanupKind.AppCacheSweep"/> read it.
    /// </summary>
    public TimeSpan? MinFileAge { get; init; }

    /// <summary>The catalogue's own <see cref="MinFileAge"/> of an adjustable temp or cache row, kept when the user's
    /// choice replaced it (<see cref="CleanupMinFileAge.Apply"/>); null on every other row.</summary>
    public TimeSpan? MinFileAgeDefault { get; init; }

    /// <summary>
    /// A folder of <see cref="Directories"/> that needs a longer age than <see cref="MinFileAge"/> (keyed by the
    /// folder path, case-insensitive): Gradle's downloaded distributions are only offered once a month old.
    /// A folder without an entry keeps the row's own age; an entry never shortens it.
    /// </summary>
    public IReadOnlyDictionary<string, TimeSpan> DirectoryMinFileAge { get; init; } =
        new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The folder is owned by SYSTEM or TrustedInstaller and an ordinary user cannot delete anything in it,
    /// so an unelevated run would free nothing and still read "done". Such a target is skipped and flagged
    /// "needs admin" without an elevated helper (see <see cref="CleanupService.SkipsWithoutAdmin(CleanupTarget, bool)"/>).
    /// </summary>
    public bool AdminOnlyDelete { get; init; }

    /// <summary>
    /// The folders are driver installer leftovers in the system drive root (<c>C:\NVIDIA</c> and the like): not a
    /// temp or cache name, so the gate is <see cref="CleanupSafety.IsDriverInstallerLeftover(string)"/> instead
    /// of <see cref="CleanupSafety.IsSafeToEmpty(string)"/>. Fixed in the catalogue; never read from the pipe.
    /// </summary>
    public bool DriverInstallerFolders { get; init; }

    /// <summary>
    /// Set only on a <see cref="CleanupKind.BrowserData"/> target: which installed browser and which data kind
    /// it cleans. Found on the own machine when the catalogue is built, never read from the pipe; the row is
    /// unelevated, so the elevated worker never resolves it.
    /// </summary>
    public BrowserDataSpec? Browser { get; init; }

    /// <summary>
    /// The Disk Cleanup handlers a <see cref="CleanupKind.DiskCleanup"/> target runs. Only two shapes are ever
    /// honoured, both fixed in the catalogue (never read from the pipe): the allow-list
    /// (<c>CleanupService.SafeVolumeCaches</c>, profile 4711) or exactly <see cref="PreviousInstallationsHandler"/>
    /// (profile 4712). Anything else runs as the allow-list, never as a handler list taken from here.
    /// </summary>
    public IReadOnlyList<string> DiskCleanupHandlers { get; init; } = [];

    /// <summary>
    /// Set by the app for a run that also cleans the component store itself (DISM): Disk Cleanup then leaves out its
    /// "Update Cleanup" handler, which is the same work behind the same servicing lock and kept cleanmgr waiting
    /// until its time limit. Only ever removes a handler from the allow-list, never adds one.
    /// </summary>
    public bool SkipsUpdateCleanup { get; init; }

    /// <summary>The Disk Cleanup handler that removes the Windows.old folder and the upgrade folders.</summary>
    public const string PreviousInstallationsHandler = "Previous Installations";

    /// <summary>True for the one Disk Cleanup target that runs only the previous-installations handler.</summary>
    public bool RunsPreviousInstallations =>
        Kind == CleanupKind.DiskCleanup
        && DiskCleanupHandlers is [var only]
        && string.Equals(only, PreviousInstallationsHandler, StringComparison.OrdinalIgnoreCase);
}
