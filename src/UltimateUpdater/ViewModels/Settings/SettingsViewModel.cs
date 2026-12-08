using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.ViewModels.Settings;

/// <summary>Settings apply instantly (no Save button for toggles) and persist immediately.</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly LoggingService _logging;
    private readonly ThemeService _themeService;
    private readonly AutostartService _autostart;
    private readonly Func<Task<Services.SelfUpdate.SelfUpdateCheckOutcome>>? _checkForUpdates;

    /// <summary>Whether a source's own tool was last seen missing on this machine. Optional: a caller that cannot answer shows every source.</summary>
    private readonly Func<string, bool>? _isSourceNotInstalled;

    /// <summary>Snapshot of the table's rows when Settings was opened, keyed like <c>MainViewModel.PackageKey</c>, so the ignore list can show a real name instead of the raw key. See <see cref="ShowIgnoreList"/>.</summary>
    private readonly IReadOnlyDictionary<string, string> _ignoredPackageNames;

    [ObservableProperty]
    private int scanIntervalMinutes;

    [ObservableProperty]
    private bool scanOnStart;

    [ObservableProperty]
    private bool scanRespectMetered;

    [ObservableProperty]
    private bool preselectCritical;

    [ObservableProperty]
    private bool createRestorePoint;

    /// <summary>When the uninstall window makes a restore point; the settings row's combo box selects it by the option's tag.</summary>
    [ObservableProperty]
    private UninstallBackupMode uninstallBackup;

    [ObservableProperty]
    private int maxParallelInstalls;

    [ObservableProperty]
    private int holdBackDays;

    /// <summary>How many sources' scans may run at once, the scan side of the same pair.</summary>
    [ObservableProperty]
    private int maxParallelSources;

    /// <summary>False until either parallelism slider has been moved by hand; mirrors <see cref="Models.Settings.AppSettings.ParallelismChosenByUser"/> and drives the "set automatically" caption. Once true it stays true on this machine, short of a factory reset.</summary>
    [ObservableProperty]
    private bool parallelismChosenByUser;

    /// <summary>Where the registry cleaner's mandatory pre-write backup is saved.</summary>
    [ObservableProperty]
    private string registryBackupFolder;

    /// <summary>How many of those backups are kept before the oldest is pruned.</summary>
    [ObservableProperty]
    private int registryBackupRetentionCount;

    /// <summary>How many days of logs are kept. A stored value that is not an offered one (a hand-edited settings.json) is shown as the nearest offered one but not written back until the user picks; housekeeping keeps using the stored value until then.</summary>
    [ObservableProperty]
    private int logRetentionDays;

    /// <summary>Same "shown as the nearest offered value, not written back until picked" contract as <see cref="LogRetentionDays"/>.</summary>
    [ObservableProperty]
    private int historyRetentionDays;

    /// <summary>Hand files this app downloads itself to the installed antivirus before running them.</summary>
    [ObservableProperty]
    private bool scanDownloads;

    [ObservableProperty]
    private bool notifyOnFound;

    [ObservableProperty]
    private bool notifyCriticalOnly;

    [ObservableProperty]
    private bool autostartEnabled;

    [ObservableProperty]
    private bool closeToTray;

    [ObservableProperty]
    private bool autoUpdateCheck;

    /// <summary>Inverted from the settings root's CleanupReminderOff so the switch reads naturally; the banner's "never again" sets that flag directly.</summary>
    [ObservableProperty]
    private bool cleanupReminderEnabled;

    /// <summary>Measure the cleanup areas in the background at startup (see <c>AppSettings.CleanupPrescanAtStartup</c>).</summary>
    [ObservableProperty]
    private bool cleanupPrescanAtStartup;

    /// <summary>File targets go to the recycle bin instead of being deleted outright; read when a cleanup starts. A target that needs admin rights ignores it.</summary>
    [ObservableProperty]
    private bool cleanupRecycleInsteadOfDelete;

    [ObservableProperty]
    private string selectedTheme;

    /// <summary>Off: the app's own blue. On: the accent colour from the Windows settings.</summary>
    [ObservableProperty]
    private bool useSystemAccent;

    [ObservableProperty]
    private string selectedLanguage;

    public LocalizationService Loc => LocalizationService.Instance;

    public IReadOnlyList<IntervalOption> IntervalOptions { get; } =
    [
        new(0, "SettingsIntervalOff"),
        new(360, "SettingsIntervalHours6"),
        new(720, "SettingsIntervalHours12"),
        new(1440, "SettingsIntervalDaily"),
        new(10080, "SettingsIntervalWeekly"),
    ];

    /// <summary>How many registry-cleanup backups to keep before the oldest is pruned.</summary>
    public IReadOnlyList<RetentionOption> RetentionCountOptions { get; } = [new(3), new(5), new(10), new(20)];

    /// <summary>Shown next to both parallelism sliders until either one is moved by hand.</summary>
    public bool ShowParallelismAutoNote => !ParallelismChosenByUser;

    /// <summary>How long a day's log file is kept before the housekeeping at the next start removes it.</summary>
    public IReadOnlyList<DayOption> LogRetentionOptions { get; } =
        [new(3), new(7), new(30), new(365)];

    /// <summary>How long an install-history row is kept; the same offered values as the log, in a separate list for a separate setting.</summary>
    public IReadOnlyList<DayOption> HistoryRetentionOptions { get; } =
        [new(3), new(7), new(30), new(365)];

    /// <summary>How long a new version is held back: shown, but not preselected or announced.</summary>
    public IReadOnlyList<HoldBackOption> HoldBackOptions { get; } = HoldBack.AllowedDays.Select(days => new HoldBackOption(days)).ToList();

    /// <summary>Where the log files are, shown beside the button that opens them.</summary>
    public string LogFolder => AppPaths.LogsDirectory;

    /// <summary>Where the last ten one-click error reports are saved.</summary>
    public string ReportsFolder => ErrorReportBuilder.ReportsDirectory;

    /// <summary>Where settings, history, caches, logs and reports actually live right now.</summary>
    public string DataFolder => AppPaths.DataDirectory;

    /// <summary>The running version, e.g. "Version 0.1.0".</summary>
    public string CurrentVersionText =>
        string.Format(Loc["SettingsCurrentVersion"], Services.SelfUpdate.SelfUpdateService.CurrentVersion);

    /// <summary>Same version text, worded for the About card.</summary>
    public string AboutVersionText =>
        string.Format(Loc["AboutVersion"], Services.SelfUpdate.SelfUpdateService.CurrentVersion);

    /// <summary>The full legal notes behind the short About line, one paragraph each, for its tooltip.</summary>
    public string AboutLegalFull =>
        string.Join("\n\n", Loc["AboutThirdParty"], Loc["AboutTrademarks"], Loc["AboutIcons"]);

    /// <summary>The version, with the result of the last "check now" appended when there is one.</summary>
    public string VersionAndStatus =>
        string.IsNullOrEmpty(UpdateStatusText) ? CurrentVersionText : $"{CurrentVersionText}   ·   {UpdateStatusText}";

    // The state is stored, not the rendered sentence, so a language switch re-renders it.
    private UpdateStatus _updateStatus;

    private void SetUpdateStatus(UpdateStatus status)
    {
        _updateStatus = status;
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(VersionAndStatus));
    }

    public string UpdateStatusText => _updateStatus switch
    {
        UpdateStatus.Checking => Loc["SettingsCheckingUpdates"],
        UpdateStatus.Available => Loc["SelfUpdateTitle"],
        UpdateStatus.UpToDate => Loc["SettingsUpToDate"],
        UpdateStatus.CheckFailed => Loc["SettingsCheckFailed"],
        _ => string.Empty,
    };

    [ObservableProperty]
    private bool isCheckingUpdates;

    public SettingsViewModel(
        SettingsService settings,
        LoggingService logging,
        ThemeService themeService,
        AutostartService autostart,
        IReadOnlyList<string>? sourceIds = null,
        Func<Task<Services.SelfUpdate.SelfUpdateCheckOutcome>>? checkForUpdates = null,
        IReadOnlyDictionary<string, string>? ignoredPackageNames = null,
        Func<string, bool>? isSourceNotInstalled = null)
    {
        _settings = settings;
        _logging = logging;
        _themeService = themeService;
        _autostart = autostart;
        _checkForUpdates = checkForUpdates;
        _ignoredPackageNames = ignoredPackageNames ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _isSourceNotInstalled = isSourceNotInstalled;

        // A broken data-folder pointer falls back silently where AppPaths resolves it, before any logger exists; this is the first place that owns one, so the line is written here.
        if (AppPaths.ConsumePointerFallbackReason() is { } fallbackReason)
            _logging.Warn(fallbackReason);

        // Same deferred logging, for the one-time legacy folder-name migration.
        if (AppPaths.ConsumeLegacyDataFolderMigrationMessage() is { } migrationMessage)
            _logging.Info(migrationMessage);

        if (AppPaths.ConsumeLegacyDataFolderMigrationFailure() is { } migrationFailure)
            _logging.Warn(migrationFailure);

        // And for the one-time move of the logs, cache and reports to the local app data folder.
        if (AppPaths.ConsumeLocalFolderMigrationMessage() is { } localMessage)
            _logging.Info(localMessage);

        if (AppPaths.ConsumeLocalFolderMigrationFailure() is { } localFailure)
            _logging.Warn(localFailure);

        SourceToggles = (sourceIds ?? [])
            .Select(id => new SourceToggle(
                id, settings.Current.Sources.GetValueOrDefault(id, true), SetSourceEnabled,
                _isSourceNotInstalled?.Invoke(id) ?? false))
            .OrderBy(t => t.Display, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var view = CollectionViewSource.GetDefaultView(SourceToggles);
        view.Filter = FilterSourceToggle;
        SourceToggleView = view;

        NetworkTargets = NetworkTargetCatalog
            .Where(target => target.SourceIds.Count == 0
                || target.SourceIds.Any(id => !(_isSourceNotInstalled?.Invoke(id) ?? false)))
            .ToList();

        var current = settings.Current;
        scanIntervalMinutes = NearestScanInterval(ScheduleMinutes(current.Automation.ScanSchedule));
        scanOnStart = current.Scan.OnStart;
        scanRespectMetered = current.Automation.Conditions.RespectMetered;
        preselectCritical = current.Install.PreselectCritical;
        createRestorePoint = current.Install.CreateRestorePoint;
        uninstallBackup = current.Install.UninstallBackup;
        maxParallelInstalls = current.Install.MaxParallelInstalls;
        holdBackDays = current.Install.HoldBackDays;
        maxParallelSources = current.Scan.MaxParallelSources;
        parallelismChosenByUser = current.ParallelismChosenByUser;
        registryBackupFolder = current.RegistryCleanup.BackupFolder;
        _acceptedRegistryBackupFolder = registryBackupFolder;
        registryBackupRetentionCount = NearestRegistryBackupRetention(current.RegistryCleanup.RetentionCount);
        logRetentionDays = NearestLogRetention(current.Logs.RetentionDays);
        historyRetentionDays = NearestHistoryRetention(current.HistoryRetentionDays);
        BuildKeepForOptions();
        scanDownloads = current.Security.ScanDownloads;
        Services.Security.MalwareScanner.ScanDownloads = scanDownloads;
        notifyOnFound = current.Notify.OnFound;
        notifyCriticalOnly = current.Notify.CriticalOnly;
        autostartEnabled = current.Autostart;
        closeToTray = current.Ui.CloseToTray;
        autoUpdateCheck = current.SelfUpdate.Enabled;
        cleanupReminderEnabled = !current.CleanupReminderOff;
        cleanupRecycleInsteadOfDelete = current.CleanupRecycleInsteadOfDelete;
        cleanupPrescanAtStartup = current.CleanupPrescanAtStartup;
        selectedTheme = current.Ui.Theme;
        useSystemAccent = current.Ui.UseSystemAccent;
        selectedLanguage = current.Ui.Language;

        RebuildExcludedPaths();
    }

    partial void OnScanIntervalMinutesChanged(int value) => Apply(s => s.Automation.ScanSchedule = value <= 0
        ? new AutomationSchedule { Kind = ScheduleKind.Off }
        : new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = Math.Max(1, value / 60) });

    partial void OnScanOnStartChanged(bool value) => Apply(s => s.Scan.OnStart = value);

    partial void OnScanRespectMeteredChanged(bool value) => Apply(s => s.Automation.Conditions.RespectMetered = value);

    partial void OnPreselectCriticalChanged(bool value) => Apply(s => s.Install.PreselectCritical = value);

    partial void OnCreateRestorePointChanged(bool value) => Apply(s => s.Install.CreateRestorePoint = value);

    partial void OnUninstallBackupChanged(UninstallBackupMode value) => Apply(s => s.Install.UninstallBackup = value);

    partial void OnHoldBackDaysChanged(int value) => Apply(s => s.Install.HoldBackDays = value);

    partial void OnMaxParallelInstallsChanged(int value) => ApplyParallelismChange(s => s.Install.MaxParallelInstalls = value);

    partial void OnMaxParallelSourcesChanged(int value) => ApplyParallelismChange(s => s.Scan.MaxParallelSources = value);

    partial void OnParallelismChosenByUserChanged(bool value) => OnPropertyChanged(nameof(ShowParallelismAutoNote));

    /// <summary>Set only while <see cref="ReloadFromSettings"/> writes the parallelism values back from a reloaded or reset settings object, so the setters do not re-pin the flag a factory reset just cleared.</summary>
    private bool _suppressParallelismPin;

    /// <summary>Moving either slider by hand is what "chosen by the user" means: the hardware auto-tune at startup never touches these settings again.</summary>
    private void ApplyParallelismChange(Action<Models.Settings.AppSettings> change)
    {
        Apply(s =>
        {
            change(s);
            if (!_suppressParallelismPin)
                s.ParallelismChosenByUser = true;
        });

        if (!_suppressParallelismPin)
            ParallelismChosenByUser = true;
    }

    partial void OnRegistryBackupRetentionCountChanged(int value) => Apply(s => s.RegistryCleanup.RetentionCount = value);

    partial void OnLogRetentionDaysChanged(int value)
    {
        Apply(s => s.Logs.RetentionDays = value);
        RefreshKeepFor();
    }

    partial void OnHistoryRetentionDaysChanged(int value)
    {
        Apply(s => s.HistoryRetentionDays = value);
        RefreshKeepFor();
    }

    /// <summary>The smallest offered value at least what is stored, so the dropdown is never blank and never claims a shorter retention than the one in force: a stored 14 shows as 30, since 7 would promise deleting files that are still kept.</summary>
    internal int NearestLogRetention(int days) =>
        LogRetentionOptions.FirstOrDefault(option => option.Days >= days)?.Days
        ?? LogRetentionOptions[^1].Days;

    /// <summary>Same rule as <see cref="NearestLogRetention"/> for the registry backup count.</summary>
    internal int NearestRegistryBackupRetention(int count) =>
        RetentionCountOptions.FirstOrDefault(option => option.Count >= count)?.Count
        ?? RetentionCountOptions[^1].Count;

    /// <summary>The combo's minutes for a stored scan schedule, until the schedule editor replaces the combo: Off is 0,
    /// an interval its hours, daily and weekly their length, a sign-in schedule counts as daily.</summary>
    internal static int ScheduleMinutes(AutomationSchedule schedule) => schedule.Kind switch
    {
        ScheduleKind.Off => 0,
        ScheduleKind.Interval => schedule.IntervalHours * 60,
        ScheduleKind.Weekly => 10080,
        _ => 1440,
    };

    /// <summary>The offered interval closest to the stored one. Off (0) is picked only for 0 itself or below: a stored 60 minutes means a scan was wanted and must not turn into "never".</summary>
    internal int NearestScanInterval(int minutes)
    {
        if (minutes <= 0)
            return 0;

        return IntervalOptions
            .Where(option => option.Minutes > 0)
            .OrderBy(option => Math.Abs(option.Minutes - minutes))
            .First().Minutes;
    }

    /// <summary>Same rule as <see cref="NearestLogRetention"/>, kept separate because the two lists may diverge.</summary>
    internal int NearestHistoryRetention(int days) =>
        HistoryRetentionOptions.FirstOrDefault(option => option.Days >= days)?.Days
        ?? HistoryRetentionOptions[^1].Days;

    partial void OnScanDownloadsChanged(bool value)
    {
        Apply(s => s.Security.ScanDownloads = value);
        // The sources are built without settings, so the scanner reads this static gate.
        Services.Security.MalwareScanner.ScanDownloads = value;
    }

    partial void OnNotifyOnFoundChanged(bool value) => Apply(s => s.Notify.OnFound = value);

    partial void OnNotifyCriticalOnlyChanged(bool value) => Apply(s => s.Notify.CriticalOnly = value);

    partial void OnCloseToTrayChanged(bool value) => Apply(s => s.Ui.CloseToTray = value);

    partial void OnAutoUpdateCheckChanged(bool value) => Apply(s => s.SelfUpdate.Enabled = value);

    partial void OnCleanupReminderEnabledChanged(bool value) => Apply(s => s.CleanupReminderOff = !value);

    partial void OnCleanupRecycleInsteadOfDeleteChanged(bool value) => Apply(s => s.CleanupRecycleInsteadOfDelete = value);

    partial void OnCleanupPrescanAtStartupChanged(bool value) => Apply(s => s.CleanupPrescanAtStartup = value);

    partial void OnSelectedThemeChanged(string value)
    {
        Apply(s => s.Ui.Theme = value);
        _themeService.Apply(value);
    }

    partial void OnUseSystemAccentChanged(bool value)
    {
        Apply(s => s.Ui.UseSystemAccent = value);
        _themeService.SetUseSystemAccent(value);
    }

    partial void OnSelectedLanguageChanged(string value)
    {
        Apply(s => s.Ui.Language = value);
        LocalizationService.Instance.Apply(value);

        // Computed text bound in this window, not reached by the Loc[...] bindings.
        OnPropertyChanged(nameof(ExcludedPathsHeaderText));
        OnPropertyChanged(nameof(AboutVersionText));
        OnPropertyChanged(nameof(AboutLegalFull));

        // Loc[...] bindings refresh through the localization service, but the interval items are plain objects with their own Display property.
        foreach (var option in IntervalOptions)
            option.RefreshDisplay();

        foreach (var option in RetentionCountOptions)
            option.RefreshDisplay();

        foreach (var option in HoldBackOptions)
            option.RefreshDisplay();

        foreach (var option in LogRetentionOptions)
            option.RefreshDisplay();

        foreach (var option in HistoryRetentionOptions)
            option.RefreshDisplay();

        foreach (var option in KeepForOptions)
            option.RefreshDisplay();

        _keepForMixed.RefreshDisplay();

        foreach (var toggle in SourceToggles)
            toggle.RefreshDisplay();

        OnPropertyChanged(nameof(ShowAllSourcesText));
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(VersionAndStatus));

        foreach (var target in NetworkTargets)
            target.RefreshDisplay();

        // And the main window's computed text, rows and dialogs: this is where the language is normally switched.
        LanguageChanged?.Invoke();
    }

    /// <summary>Raised right after the language has been applied, so the owner can re-raise the computed text that no binding reaches (see <c>MainViewModel.RefreshLocalizedText</c>).</summary>
    public event Action? LanguageChanged;

    partial void OnAutostartEnabledChanged(bool value)
    {
        // The registry write can fail on a locked-down machine; reflect reality rather than the wish.
        if (!_autostart.TrySet(value))
        {
            AutostartEnabled = _autostart.IsEnabled();
            return;
        }

        Apply(s => s.Autostart = value);
    }

    /// <summary>The GitHub project page shown and opened from the About section.</summary>
    public const string RepositoryUrl = "https://github.com/wbgcoding/UltimateUpdater";

    [RelayCommand]
    private void OpenRepository() => UriLauncher.LaunchDetached(RepositoryUrl, _logging);

    /// <summary>Factory state in one action: every option, source switch and the ignore list go back to defaults and every file this app wrote (history, logs, caches) is deleted. Irreversible, so the confirmation is a red warning.</summary>
    [RelayCommand]
    private async Task ResetEverythingAsync()
    {
        if (!Dialogs.Confirm(
                Loc["SettingsResetEverythingConfirmHeadline"],
                Loc["SettingsResetEverythingConfirmBody"],
                confirmText: Loc["SettingsResetEverything"],
                destructive: true))
        {
            return;
        }

        _settings.Reset();
        Persist();
        ReloadFromSettings();

        // Off the UI thread: deleting every cache, history and log file can take a while.
        var failed = await Task.Run(() => AppDataCleaner.DeleteCachesAndHistory(_logging));
        _logging.Info("Application reset to factory state on user request.");
        DataReset?.Invoke();
        RefreshOpenIgnoreList();

        if (failed)
            Dialogs.Warn(Loc["SettingsDeleteDataPartialHeadline"], Loc["SettingsDeleteDataPartialBody"]);
        else
            Dialogs.Success(Loc["SettingsResetDoneHeadline"], Loc["SettingsResetDoneBody"]);
    }

    /// <summary>Set while <see cref="ReloadFromSettings"/> writes the UI-bound toggles back, so each does not round-trip through <see cref="SetSourceEnabled"/> and save settings.json again.</summary>
    private bool _suppressSourceToggleChanges;

    /// <summary>Re-reads every bound value from the (just replaced) settings object.</summary>
    internal void ReloadFromSettings()
    {
        var current = _settings.Current;

        // Through the generated properties, so theme, language and autostart really re-apply.
        ScanIntervalMinutes = NearestScanInterval(ScheduleMinutes(current.Automation.ScanSchedule));
        ScanOnStart = current.Scan.OnStart;
        ScanRespectMetered = current.Automation.Conditions.RespectMetered;
        PreselectCritical = current.Install.PreselectCritical;
        CreateRestorePoint = current.Install.CreateRestorePoint;
        UninstallBackup = current.Install.UninstallBackup;
        HoldBackDays = current.Install.HoldBackDays;

        _suppressParallelismPin = true;
        try
        {
            MaxParallelInstalls = current.Install.MaxParallelInstalls;
            MaxParallelSources = current.Scan.MaxParallelSources;
        }
        finally
        {
            _suppressParallelismPin = false;
        }
        ParallelismChosenByUser = current.ParallelismChosenByUser;

        _acceptedRegistryBackupFolder = current.RegistryCleanup.BackupFolder;
        SetRegistryBackupFolderProgrammatically(current.RegistryCleanup.BackupFolder);
        RegistryBackupRetentionCount = NearestRegistryBackupRetention(current.RegistryCleanup.RetentionCount);
        LogRetentionDays = NearestLogRetention(current.Logs.RetentionDays);
        HistoryRetentionDays = NearestHistoryRetention(current.HistoryRetentionDays);
        ScanDownloads = current.Security.ScanDownloads;
        NotifyOnFound = current.Notify.OnFound;
        NotifyCriticalOnly = current.Notify.CriticalOnly;
        AutostartEnabled = current.Autostart;
        CloseToTray = current.Ui.CloseToTray;
        AutoUpdateCheck = current.SelfUpdate.Enabled;
        CleanupReminderEnabled = !current.CleanupReminderOff;
        CleanupRecycleInsteadOfDelete = current.CleanupRecycleInsteadOfDelete;
        CleanupPrescanAtStartup = current.CleanupPrescanAtStartup;
        SelectedTheme = current.Ui.Theme;
        UseSystemAccent = current.Ui.UseSystemAccent;
        SelectedLanguage = current.Ui.Language;

        RebuildExcludedPaths();

        _suppressSourceToggleChanges = true;
        try
        {
            foreach (var toggle in SourceToggles)
                toggle.IsEnabled = current.Sources.GetValueOrDefault(toggle.Id, true);
        }
        finally
        {
            _suppressSourceToggleChanges = false;
        }

        OnPropertyChanged(nameof(AllSourcesEnabled));
    }

    /// <summary>Manual "check now" for a new app version. The check lives on the main view model, which owns the banner and the pending update; this drives it and reports the outcome in the card.</summary>
    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (_checkForUpdates is null || IsCheckingUpdates)
            return;

        IsCheckingUpdates = true;
        SetUpdateStatus(UpdateStatus.Checking);
        try
        {
            var outcome = await _checkForUpdates();
            SetUpdateStatus(outcome switch
            {
                Services.SelfUpdate.SelfUpdateCheckOutcome.Found => UpdateStatus.Available,
                Services.SelfUpdate.SelfUpdateCheckOutcome.Failed => UpdateStatus.CheckFailed,
                _ => UpdateStatus.UpToDate,
            });
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    private void SetSourceEnabled(string sourceId, bool enabled)
    {
        if (_suppressSourceToggleChanges)
            return;

        Apply(s => s.Sources[sourceId] = enabled);
        // Keeps the "all sources" tri-state in step when a single source is toggled.
        OnPropertyChanged(nameof(AllSourcesEnabled));
    }

    private void Apply(Action<Models.Settings.AppSettings> change)
    {
        change(_settings.Current);
        Persist();
    }

    /// <summary>Every checkbox in this window ends up here, so the write is deferred and coalesced instead of blocking the UI thread per click (see <see cref="SettingsService.SaveDeferred"/>).</summary>
    private void Persist() => _settings.SaveDeferred();
}
