namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// One instruction from the app to the elevated cleanup worker. The worker validates every id against its
/// own <see cref="CleanupCatalog"/> and ignores anything it does not recognise, so nothing that arrives over
/// the pipe can widen what an elevated process touches.
/// </summary>
public sealed class CleanupCommand
{
    /// <summary>"scan" (measure only), "clean", "analyze" (a read-only DISM component store
    /// measurement, which needs no target ids at all) or "leftovers" (remove the chosen traces of a removed
    /// program from the machine-wide places, see <see cref="LeftoverSubject"/>; no target ids either). The
    /// session ends by closing the pipe, not by a message.</summary>
    public string Command { get; set; } = string.Empty;

    public List<string> TargetIds { get; set; } = new();

    /// <summary>"scan" only: true when no window waits for the result (the startup prescan), so the worker
    /// may measure in background thread mode. Absent or false from an older sender means normal priority.</summary>
    public bool BackgroundPriority { get; set; }

    /// <summary>
    /// The app's own at-most-once-per-24-hours decision, mirroring the install-side rule via
    /// <see cref="RestorePointThrottle"/>, carried as a plain flag exactly like <see
    /// cref="UltimateUpdater.Models.InstallJobFile.CreateRestorePoint"/>: the worker obeys it and never reads the timestamp
    /// file itself. Ignored unless the command actually reaches a <see cref="CleanupKind.SystemRepair"/> or
    /// <see cref="CleanupKind.RegistryCleanup"/> target.
    /// </summary>
    public bool CreateRestorePoint { get; set; }

    /// <summary>The worker is a separate process and would otherwise report in the OS language.</summary>
    public string Language { get; set; } = "system";

    /// <summary>
    /// Registry-cleanup backup settings, carried over the pipe rather than read by the worker itself, for the
    /// same reason as <see cref="Language"/>: the elevated process has no business reaching into the
    /// unelevated user's settings.json on its own.
    /// </summary>
    public string RegistryBackupFolder { get; set; } = string.Empty;

    public int RegistryBackupRetentionCount { get; set; }

    /// <summary>
    /// Which leftover-install candidates to actually delete on a "clean". never "everything the last
    /// scan found", because that category is the one this app never bulk-selects. Ignored
    /// for every other target.
    /// </summary>
    public List<string> SelectedLeftoverPaths { get; set; } = new();

    /// <summary>
    /// What the dialog's own earlier scan already found for a registry-cleanup "clean" command. The
    /// worker cleans exactly this list instead of re-scanning the whole category itself.
    /// A "clean" command always targets one item at a time, so this needs no per-target key. Ignored for
    /// every other target.
    /// </summary>
    public List<RegistryFindingDto> RegistryFindings { get; set; } = new();

    /// <summary>
    /// Detail-list rows deselected for a "clean": the run deletes everything under the
    /// target EXCEPT what these paths name: only what stayed checked. Ignored for
    /// every target that has no detail list.
    /// </summary>
    public List<string> ExcludedEntryPaths { get; set; } = new();

    /// <summary>A "clean" only: the same run also cleans the component store through DISM, so Disk Cleanup leaves out
    /// its "Update Cleanup" handler (see <see cref="CleanupTarget.SkipsUpdateCleanup"/>). Only narrows what runs.</summary>
    public bool SkipUpdateCleanup { get; set; }

    /// <summary>A "clean" only: after its own pass the worker tries the files it found in use once more
    /// (the same safety checks, on its own list; no path travels over the pipe). Off by default.</summary>
    public bool RetryInUseOnce { get; set; }

    /// <summary>Recycle-bin "clean" only: the rows the user saw in the dialog and left ticked. An item that
    /// reached the bin after the scan is not in it and is never deleted. Null for every other command.</summary>
    public List<string>? ConfirmedEntryPaths { get; set; }

    /// <summary>Which "disconnected devices" rows to actually remove on a "clean"; never "everything
    /// the last scan found", same none-pre-selected rule as <see cref="SelectedLeftoverPaths"/>. Ignored
    /// for every other target.</summary>
    public List<string> SelectedDriverDeviceInstanceIds { get; set; } = new();

    /// <summary>Which "old driver packages" rows to actually delete on a "clean". Ignored for every other
    /// target.</summary>
    public List<string> SelectedDriverPackageNames { get; set; } = new();

    /// <summary>
    /// The unelevated app's own Temp folders (full paths of <c>%TEMP%</c> and <c>%LOCALAPPDATA%\Temp</c>). The
    /// worker may run as a different account, so it cannot tell whose Temp is the signed-in user's; it uses these
    /// only to leave them out of the all-users Temp list, never to add or delete anything.
    /// </summary>
    public List<string> CallerTempPaths { get; set; } = new();

    /// <summary>The user's own "only files older than" ages of the temp and cache rows (target id to hours). The worker
    /// never trusts them: the catalogue clamps each to its row's bounds and ignores an id that is not an adjustable row.</summary>
    public Dictionary<string, int>? MinFileAgeHours { get; set; }

    /// <summary>The unelevated app's user profile folder. The worker may run as another account, so its own
    /// profile is not the signed-in user's; the old-Python scan searches this one for virtual environments.
    /// Only ever read to count, never to delete.</summary>
    public string? CallerProfilePath { get; set; }

    /// <summary>The python and pip the unelevated app's PATH resolves to. The worker may run as another
    /// account with another PATH; the old-Python scan never offers these interpreters. Only ever widens what
    /// is kept.</summary>
    public List<string> CallerPythonOnPath { get; set; } = new();

    /// <summary>The unelevated app's protected known folders (profile, AppData, Windows, ...). The worker may
    /// run as another account whose known folders differ; it refuses to empty these too. Only ever widens
    /// what is refused, never names something to delete.</summary>
    public List<string> CallerProtectedFolders { get; set; } = new();

    /// <summary>The unelevated app's user-data folders (Documents, Desktop, Pictures, Music, Videos, Downloads):
    /// the worker refuses to empty anything below them. Same one-way rule as <see cref="CallerProtectedFolders"/>.</summary>
    public List<string> CallerUserDataFolders { get; set; } = new();

    /// <summary>The unelevated app's user SID. The worker may run as another account, whose own HKCU is
    /// not the signed-in user's; it compares this with its token user and leaves the per-user registry
    /// targets alone when they differ or this is missing.</summary>
    public string? CallerSid { get; set; }

    /// <summary>Which "older Python versions" rows to actually uninstall on a "clean" (each identified by
    /// its interpreter's python.exe path); never "everything the last scan found", same none-pre-selected
    /// rule as <see cref="SelectedDriverDeviceInstanceIds"/>. Ignored for every other target.</summary>
    public List<string> SelectedPythonVersionPaths { get; set; } = new();

    /// <summary>"leftovers" only: the removed program whose traces are looked for. Name and publisher are
    /// text from its registry entry; they only select what to look at.</summary>
    public Uninstall.LeftoverSubject? LeftoverSubject { get; set; }

    /// <summary>"leftovers" only: what the user ticked. The worker scans again itself and removes only a
    /// ticked item that its own scan still finds and its own safety check still passes.</summary>
    public List<Uninstall.LeftoverSelectionDto> SelectedLeftovers { get; set; } = new();

    /// <summary>"leftovers" only: names, publishers and folders of the programs still installed that the
    /// worker cannot read itself (Store apps, winget programs). They can only remove offers, never add one.</summary>
    public List<string> LeftoverClaimedNames { get; set; } = new();

    public List<string> LeftoverClaimedPublishers { get; set; } = new();

    public List<string> LeftoverClaimedPaths { get; set; } = new();
}
