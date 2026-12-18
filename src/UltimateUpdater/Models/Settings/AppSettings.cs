using System.Text.Json.Serialization;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Models.Settings;

/// <summary>settings.json root. schemaVersion gates future migrations.</summary>
public sealed class AppSettings
{
    /// <summary>2: the main table's publisher column starts shown; profiles saved before that keep it hidden.
    /// 3: the scan interval, AC and metered switches moved into <see cref="Automation"/> (see SettingsService.MigrateSchema).
    /// 4: an own cleanup task combines age, name and size conditions instead of one filter (<see cref="CustomCleanupTasks"/>).</summary>
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public const int CurrentSchemaVersion = 4;
    public ScanSettings Scan { get; set; } = new();

    /// <summary>Schedules, conditions and plans of everything the app starts by itself.</summary>
    public AutomationSettings Automation { get; set; } = new();

    /// <summary>The startup manager's own state (other programs' autostart); <see cref="Autostart"/> is the app's own entry.</summary>
    public StartupManagerSettings StartupManager { get; set; } = new();

    /// <summary>Source id → scanned or not. Absent means enabled, so a new source is on by default.</summary>
    public Dictionary<string, bool> Sources { get; set; } = new();

    public NotifySettings Notify { get; set; } = new();
    public InstallSettings Install { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
    public bool Autostart { get; set; }
    public SelfUpdateSettings SelfUpdate { get; set; } = new();
    public SecuritySettings Security { get; set; } = new();
    public List<string> Excludes { get; set; } = new();

    /// <summary>Name, source and date for the keys in <see cref="Excludes"/>, written with the key and removed with it
    /// (use <see cref="AddExclude"/> and <see cref="RemoveExclude"/>). <see cref="Excludes"/> stays the source of truth.</summary>
    public Dictionary<string, ExcludeInfo> ExcludeInfo { get; set; } = new();

    /// <summary>Ignores a key and remembers who and when. A key that is already ignored keeps its first date.</summary>
    public void AddExclude(string key, ExcludeInfo info)
    {
        if (!Excludes.Contains(key))
            Excludes.Add(key);
        ExcludeInfo.TryAdd(key, info);
    }

    /// <summary>Lifts an ignore together with its info; false when the key was not ignored.</summary>
    public bool RemoveExclude(string key)
    {
        ExcludeInfo.Remove(key);
        return Excludes.Remove(key);
    }

    /// <summary>Lifts every ignore and its info.</summary>
    public void ClearExcludes()
    {
        Excludes.Clear();
        ExcludeInfo.Clear();
    }

    /// <summary>Package keys (<c>PackageKey</c>, never a version key) the user wants ticked after every search.
    /// Ticking only selects: nothing installs before "Update selected". Ignored, snoozed and held-back rows stay unticked.</summary>
    public List<string> AlwaysSelect { get; set; } = new();

    /// <summary>"Remind me later"; key is the same <c>PackageKey</c>/<c>VersionKey</c> form as
    /// <see cref="Excludes"/>, value is the UTC due date. Mutually exclusive with Excludes for a given key:
    /// setting one clears the other. An expired entry is dropped lazily wherever it is looked up, and swept
    /// on load too (<see cref="SettingsService"/>) so a very long-idle install never resurrects it.</summary>
    public Dictionary<string, DateTimeOffset> Snoozed { get; set; } = new();

    /// <summary>Counts a package's repeated same-cause install failures so a row that can never succeed reads as
    /// "needs manual work" instead of staying red forever. Key is <c>PackageKey</c>, never the version key: the same
    /// package keeps failing the same way whatever version is on offer. A success removes its entry.</summary>
    public Dictionary<string, PersistentFailureRecord> PersistentFailures { get; set; } = new();

    public LogSettings Logs { get; set; } = new();
    public RegistryCleanupSettings RegistryCleanup { get; set; } = new();

    /// <summary>Cleanup target id → checked or not, from the last time the cleanup dialog was closed. An
    /// id absent here (never saved, or a catalogue target added since) keeps that target's own
    /// DefaultEnabled. Recycle bin and leftover-installs are deliberately never written here, so they can
    /// never come back pre-checked.</summary>
    public Dictionary<string, bool> CleanupSelection { get; set; } = new();

    /// <summary>The user's own cleanup profiles (named sets of ticked areas). The two built-in profiles are
    /// rules over the catalogue and are never stored here.</summary>
    public List<UltimateUpdater.Services.Cleanup.CleanupProfile> CleanupProfiles { get; set; } = [];

    /// <summary>The cleanup list's sections left open when the window was last used, by <c>CleanupGroupKey</c> name. Empty
    /// (every section closed) is the resting state; a name that no longer exists is ignored.</summary>
    public List<string> CleanupExpandedGroups { get; set; } = [];

    /// <summary>How the detail rows of an open cleanup area are ordered: a <c>CleanupSortMode</c> name. An unknown value reads as size, largest first.</summary>
    public string CleanupDetailSort { get; set; } = nameof(UltimateUpdater.Services.Cleanup.CleanupSortMode.SizeDescending);

    /// <summary>Orders the areas inside each cleanup section by size, largest first. The sections themselves keep their order.</summary>
    public bool SortAreasBySize { get; set; }

    /// <summary>The user's custom cleanup tasks, addressed by their ids.</summary>
    public List<CustomCleanupTask> CustomCleanupTasks { get; set; } = [];

    /// <summary>Id of the profile used last: a built-in id or a user profile's id. Falls back to Standard when it
    /// names a profile that no longer exists.</summary>
    public string CleanupLastProfileId { get; set; } = UltimateUpdater.Services.Cleanup.CleanupProfileIds.Standard;

    /// <summary>One-shot marker: the selection saved by older versions (<see cref="CleanupSelection"/>) was turned
    /// into a profile once, so it is never turned into a second one.</summary>
    public bool CleanupSelectionMigrated { get; set; }

    /// <summary>One-shot marker: the saved choice of the two system repair targets was reset once when they became
    /// default-off. True on a fresh install and afterwards, so a tick the user sets later is kept.</summary>
    public bool CleanupRepairDefaultsApplied { get; set; }

    /// <summary>Moves file-target cleanup to the recycle bin instead of deleting outright.
    /// Off by default; deleting is faster and the normal case. A target that needs elevation ignores this
    /// regardless of the value here (see CleanupService.CleanDirectories).</summary>
    public bool CleanupRecycleInsteadOfDelete { get; set; }

    /// <summary>Measures the cleanup areas once at startup, in the background, after the first update scan
    /// and never on battery, so the cleanup window opens with results. On by default; it only reads, it
    /// never deletes and never asks for administrator rights.</summary>
    public bool CleanupPrescanAtStartup { get; set; } = true;

    /// <summary>The recycle bin card only lists (and would delete) items whose own deletion timestamp is
    /// at least this many days old. 0 means every age, which is also the value a freshly unticked filter
    /// sets. Default 30, so a first look at the card does not immediately offer files someone may still
    /// want back.</summary>
    public int CleanupRecycleBinMinAgeDays { get; set; } = 30;

    /// <summary>Temp and cache rows keep files younger than this many hours; target id to hours. An id without an entry
    /// keeps the catalogue's own age (a day for temp rows, an hour for cache rows). Clamped to 0..720 on load and again
    /// per row where the catalogue is built (a temp row never goes below one hour).</summary>
    public Dictionary<string, int> CleanupMinFileAgeHours { get; set; } = [];

    /// <summary>Right-click "permanently exclude": detail-list entries the user never wants shown again. Full path,
    /// case-insensitive (a registry finding's key path counts too). Applied by unchecking a matching entry whenever
    /// <c>SetEntries</c> runs (<c>CleanupViewModel.ApplyPermanentExclusions</c>); it changes what starts checked, never
    /// what the scan reports, so a stale entry is simply never matched.</summary>
    public List<string> CleanupPermanentlyExcludedPaths { get; set; } = [];

    /// <summary>Uninstaller suggestions the user hid with "Dismiss": the suggestion's stable key ("dup:", "empty:" or "unused:"
    /// plus a name or entry key), case-insensitive. A listed key is never suggested again; a stale one is simply never matched.</summary>
    public List<string> UninstallSuggestionsDismissed { get; set; } = [];

    /// <summary>The uninstaller hides entries that cannot be removed there (this app, a driver a device uses, an entry
    /// without any way to remove it). On by default; the window's filter switch sets it.</summary>
    public bool UninstallerHideUnavailable { get; set; } = true;

    /// <summary>The uninstaller hides games (<see cref="UltimateUpdater.Services.Uninstall.InstalledProgramEntry.IsGame"/>). Off by default; the window's second filter switch sets it.</summary>
    public bool UninstallerHideGames { get; set; }

    internal const int MaxUninstallerFilterMegabytes = 1_000_000;

    public List<string> UninstallerFilterRisks { get; set; } = [];

    public List<string> UninstallerFilterKinds { get; set; } = [];

    public bool UninstallerFilterLast30Days { get; set; }

    /// <summary>The minimum size in megabytes. Zero leaves sizes unrestricted.</summary>
    public int UninstallerFilterMinMegabytes { get; set; }

    public bool UninstallerShowSystemEntries { get; set; }

    /// <summary>How readily the uninstaller suggests a long-unused program: the name of an
    /// <see cref="UltimateUpdater.Services.Uninstall.UninstallSuggestionSensitivity"/> ("Careful", "Normal" or "Eager").</summary>
    public string UninstallerSuggestionSensitivity { get; set; } = nameof(UltimateUpdater.Services.Uninstall.UninstallSuggestionSensitivity.Normal);

    /// <summary>True switches off the quiet dot on the main window's cleanup button (shown when a lot
    /// of space can be freed or the system drive is nearly full).</summary>
    public bool CleanupHintOff { get; set; }

    /// <summary>The old banner's "never again" flag. Read once so Normalize can carry it over to
    /// <see cref="CleanupHintOff"/>, never written again (null is skipped).</summary>
    [JsonPropertyName("cleanupReminderOff")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyCleanupReminderOff { get; set; }

    /// <summary>
    /// False until a parallelism slider (<see cref="ScanSettings.MaxParallelSources"/>,
    /// <see cref="InstallSettings.MaxParallelInstalls"/>) is moved by hand. While false, the startup hardware
    /// auto-tune may keep rewriting both values; once true nothing re-tunes them. A factory reset clears it.
    /// </summary>
    public bool ParallelismChosenByUser { get; set; }

    /// <summary>
    /// How long an install-history row is kept; same contract as <see cref="LogSettings.RetentionDays"/> (housekeeping
    /// runs at start-up). A separate field so the log and the history are pruned independently.
    /// </summary>
    public int HistoryRetentionDays { get; set; } = 30;
}

public sealed class ScanSettings
{
    public bool OnStart { get; set; } = true;

    // Schema 2 files keep these three under "scan"; they are read once so MigrateSchema can move them to
    // AutomationSettings and are never written again (null is skipped).
    [JsonPropertyName("intervalMinutes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyIntervalMinutes { get; set; }

    [JsonPropertyName("onlyOnAc")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyOnlyOnAc { get; set; }

    [JsonPropertyName("respectMetered")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyRespectMetered { get; set; }

    /// <summary>
    /// Caps how many sources scan at once (<see cref="ScanOrchestrator"/>'s gate). 1 to 16; the startup
    /// hardware auto-tune sets the initial value, see <see cref="AppSettings.ParallelismChosenByUser"/>. The default
    /// only matters before that tune has run or for a settings object built without it (tests).
    /// </summary>
    public int MaxParallelSources { get; set; } = 8;
}

public sealed class NotifySettings
{
    public bool OnFound { get; set; } = true;
    public bool CriticalOnly { get; set; }
}

/// <summary>Whether the uninstall window creates a system restore point before a run.</summary>
public enum UninstallBackupMode
{
    /// <summary>Only when the run needs administrator rights or removes a row rated Risky.</summary>
    Automatic,

    /// <summary>Before every run.</summary>
    Always,

    /// <summary>Never.</summary>
    Off,
}

public sealed class InstallSettings
{
    public bool PreselectCritical { get; set; } = true;
    public bool CreateRestorePoint { get; set; } = true;

    /// <summary>When the uninstall window makes a restore point before it removes programs; see <see cref="UninstallBackupMode"/>.</summary>
    public UninstallBackupMode UninstallBackup { get; set; } = UninstallBackupMode.Automatic;

    /// <summary>
    /// How many installs may run at once (winget items among themselves, and different sources against
    /// each other); every other single source still stays one at a time internally. Clamped to 1-5 in
    /// <see cref="SettingsService"/>'s Normalize, and clamped again by the elevated worker itself, which
    /// never trusts a job field blindly.
    /// </summary>
    public int MaxParallelInstalls { get; set; } = 3;

    /// <summary>
    /// Versions released fewer days ago than this are shown but neither preselected nor announced; 0 is off.
    /// One of 0, 1, 3, 7, 14 (snapped in <see cref="SettingsService"/>'s Normalize). Only works where the source knows the release date.
    /// </summary>
    public int HoldBackDays { get; set; }
}

/// <summary>theme/language: "system" or an explicit code (a theme name, or one of LocalizationService.SupportedLanguages).</summary>
public sealed class UiSettings
{
    public bool TutorialDone { get; set; }

    /// <summary>The newest app version this install has started as ("1.2.0"); null until the first start. A higher running version opens the "Updated" window once.</summary>
    public string? LastSeenVersion { get; set; }

    public string Theme { get; set; } = "system";

    /// <summary>Off: the app's own blue (#0078D4). On: the accent colour from the Windows settings.</summary>
    public bool UseSystemAccent { get; set; }
    public string Language { get; set; } = "system";
    public WindowPlacement? WindowPlacement { get; set; }
    public WindowPlacement? UninstallerWindowPlacement { get; set; }
    public WindowPlacement? CleanupWindowPlacement { get; set; }
    public WindowPlacement? LargeItemsWindowPlacement { get; set; }
    /// <summary>
    /// Off by default: with it on, closing the window leaves the app running invisibly, so the next launch seems to
    /// do nothing.
    /// </summary>
    public bool CloseToTray { get; set; }

    /// <summary>The two overview toggles in the table's filter chips; remembered between runs. Ignored and
    /// snoozed rows stay out of the table unless <see cref="ShowIgnored"/> is on.</summary>
    public bool ShowIgnored { get; set; }
    public bool HideManual { get; set; }

    /// <summary>How the main table is grouped: "category" (by kind of update) or "source" (by where it came from). An unknown value reads as "category".</summary>
    public string GroupBy { get; set; } = "category";

    /// <summary>The update history window shows its entries in collapsible runs (one install run per group); off gives the flat list. A factory reset turns it back on.</summary>
    public bool HistoryGrouped { get; set; } = true;

    /// <summary>When the last scan that ran to the end finished (UTC); null until one has. Drives the "Checked today at ..." line, so it survives a restart. A factory reset clears it.</summary>
    public DateTimeOffset? LastScanCompleted { get; set; }

    /// <summary>Per-table column visibility and sort, keyed by table id ("main", "history",
    /// "cleanup", "uninstaller"). Column widths are deliberately not part of this: none of these tables has a
    /// resize handle, so there is never a dragged width to remember.</summary>
    public Dictionary<string, TableLayoutState> Tables { get; set; } = new();
}

/// <summary>One table's remembered column chooser state. HiddenColumns holds ids from that
/// table's own static column list (declared in its view model); an id no longer in that list (a
/// removed column, or a typo from hand-editing settings.json) is simply ignored wherever this is
/// read, never an error.</summary>
public sealed class TableLayoutState
{
    public List<string> HiddenColumns { get; set; } = new();

    /// <summary>
    /// A column whose CODE default is hidden (main table's "source"/"publisher") records an
    /// explicit opt-IN here instead of in <see cref="HiddenColumns"/>. An id simply absent from both
    /// lists always keeps its own code default: for a normal, default-visible column that means shown,
    /// unchanged from the code default; for a default-hidden one it means hidden, which is what makes a
    /// settings.json saved before a default-hidden column existed behave exactly like a fresh install
    /// for it, rather than reading its total silence about the column as "shown".
    /// </summary>
    public List<string> ShownColumns { get; set; } = new();

    /// <summary>
    /// Main table only: columns the user ticked in the chooser, kept visible even while no row has a value
    /// for them (a column that is empty and not listed here hides itself). Stored as is, never rebuilt from
    /// the code defaults.
    /// </summary>
    public List<string> PinnedColumns { get; set; } = new();

    public string? SortColumn { get; set; }
    public bool SortDescending { get; set; }
}

/// <summary>
/// Enabled is the automatic check at start and with the interval scan. Off by default: the check contacts
/// GitHub, so it waits for the user's consent; "Check now" in the settings always works.
/// </summary>
public sealed class SelfUpdateSettings
{
    public bool Enabled { get; set; } = false;
    public bool CheckOnStart { get; set; } = true;

    /// <summary>True once the one-time "check for new versions now and then?" question has been answered (either way), or the check was already on. A factory reset asks again.</summary>
    public bool OfferAnswered { get; set; }

    /// <summary>The newest app version the tray balloon already announced, so one release is announced once. A factory reset forgets it.</summary>
    public string? LastNotifiedVersion { get; set; }
}

/// <summary>
/// Extra checks on files the app downloads ITSELF (the self-update artifact, the NVIDIA driver installer).
/// Package managers fetch and verify their own downloads and are unaffected by anything here.
/// </summary>
public sealed class SecuritySettings
{
    /// <summary>
    /// Hand a downloaded file to the installed antivirus before running it. On by default (existing
    /// profiles were switched on once by the schema 3 step): it only ever applies to the few files this
    /// app fetches on its own, costs a few seconds per installer, and fails open: no antivirus, or one
    /// that cannot answer, never blocks an update. It can still be switched off.
    /// </summary>
    public bool ScanDownloads { get; set; } = true;
}
