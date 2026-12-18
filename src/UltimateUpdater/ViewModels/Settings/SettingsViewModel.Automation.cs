using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.ViewModels.Settings;

// The "Automation" page: background runs and their conditions, the scan schedule, automatic updates, cleanup plans,
// timers for the user's own tasks and the programs kept off at startup. Every setter writes the settings and saves
// them deferred; the save request makes the app's debounced task sync follow.
public partial class SettingsViewModel : ObservableObject
{
    private SettingsAutomationLinks? _links;
    private IDisposable? _statusSubscription;
    private CleanupProfileStore? _cleanupProfiles;
    private CustomCleanupTaskStore? _customTasks;

    /// <summary>True while the page's values are written from the settings object (open, reset): the setters then do not write back.</summary>
    private bool _loadingAutomation;

    /// <summary>Opens the cleanup window for a plan's profile (the id is the argument). Set by the owner of the window; null does nothing.</summary>
    internal Action<string>? OpenCleanupProfile { get; set; }

    /// <summary>Asks before a cleanup plan is removed; a test replaces it.</summary>
    internal Func<bool> ConfirmPlanRemoval { get; set; } = () => Dialogs.Confirm(
        LocalizationService.Instance["AutoCleanupRemove"],
        LocalizationService.Instance["AutoCleanupRemoveConfirm"],
        confirmText: LocalizationService.Instance["AutoCleanupRemove"]);

    /// <summary>Background tasks (the app waking up without its window) are wanted.</summary>
    [ObservableProperty]
    private bool backgroundTasks;

    /// <summary>The app's own Windows service wakes the runs where the install allows it (per-machine installs).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAutoUpdateAdminNote))]
    private bool useService;

    [ObservableProperty]
    private bool onlyOnAc;

    /// <summary>The metered-connection condition (moved here from the scan card).</summary>
    [ObservableProperty]
    private bool respectMetered;

    [ObservableProperty]
    private bool quietWhileBusy;

    /// <summary>Minutes a tray start waits before its first scan.</summary>
    [ObservableProperty]
    private int startupDelayMinutes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAutoUpdateAdminNote))]
    private bool autoUpdateEnabled;

    [ObservableProperty]
    private AutomationMode autoUpdateMode;

    /// <summary>The run is limited to the programs on <see cref="ListedPrograms"/>.</summary>
    [ObservableProperty]
    private bool autoUpdateOnlyListed;

    [ObservableProperty]
    private bool skipRunning;

    [ObservableProperty]
    private bool onlyCritical;

    /// <summary>Why the last sync of the background tasks failed; null when it went fine.</summary>
    [ObservableProperty]
    private string? automationError;

    /// <summary>A change to the service config waits for the Windows prompt.</summary>
    [ObservableProperty]
    private bool serviceConfigPending;

    [ObservableProperty]
    private AutomationScheduleViewModel scanSchedule = null!;

    [ObservableProperty]
    private AutomationScheduleViewModel autoUpdateSchedule = null!;

    public IReadOnlyList<ChoiceOption<int>> StartupDelayOptions { get; } = new int[] { 0, 2, 5, 10, 30 }
        .Select(minutes => new ChoiceOption<int>(minutes, () => minutes == 0
            ? LocalizationService.Instance["AutomationDelayNone"]
            : string.Format(LocalizationService.Instance["AutomationDelayMinutes"], minutes)))
        .ToList();

    public IReadOnlyList<ChoiceOption<AutomationMode>> ModeOptions { get; } =
    [
        new(AutomationMode.Ask, () => LocalizationService.Instance["AutomationModeAsk"]),
        new(AutomationMode.Automatic, () => LocalizationService.Instance["AutomationModeAutomatic"]),
    ];

    /// <summary>"All updates" or "Only the programs on my list".</summary>
    public IReadOnlyList<ChoiceOption<bool>> ScopeOptions { get; } =
    [
        new(false, () => LocalizationService.Instance["AutoUpdateScopeAll"]),
        new(true, () => LocalizationService.Instance["AutoUpdateScopeListed"]),
    ];

    /// <summary>The programs an "only my list" run is limited to, by name where the last scan knows it, else by key.</summary>
    public ObservableCollection<PackageKeyRow> ListedPrograms { get; } = [];

    /// <summary>The programs never updated automatically.</summary>
    public ObservableCollection<PackageKeyRow> ExcludedPrograms { get; } = [];

    /// <summary>One check per source; none checked means all of them.</summary>
    public ObservableCollection<AutoUpdateSourceToggle> AutoUpdateSources { get; } = [];

    /// <summary>The profiles a cleanup plan can run.</summary>
    public ObservableCollection<CleanupProfileOption> CleanupProfileChoices { get; } = [];

    public ObservableCollection<CleanupPlanViewModel> CleanupPlans { get; } = [];

    public ObservableCollection<CustomTaskTimerViewModel> CustomTaskTimers { get; } = [];

    public ObservableCollection<StartupPinRow> StartupPins { get; } = [];

    /// <summary>How many kept-off programs show without opening the expander.</summary>
    private const int VisibleStartupPins = 3;

    /// <summary>The first kept-off programs, always visible.</summary>
    public ObservableCollection<StartupPinRow> FirstStartupPins { get; } = [];

    /// <summary>The kept-off programs past the first few, behind a closed expander.</summary>
    public ObservableCollection<StartupPinRow> MoreStartupPins { get; } = [];

    public bool HasMoreStartupPins => MoreStartupPins.Count > 0;

    public string MoreStartupPinsText => string.Format(Loc["UninstallConfirmMore"], MoreStartupPins.Count);

    /// <summary>Title of the own tasks card, with the number of tasks once there is one.</summary>
    public string CustomTaskTimersHeader =>
        CustomTaskTimers.Count == 0 ? Loc["CustomTaskTimersTitle"] : $"{Loc["CustomTaskTimersTitle"]} ({CustomTaskTimers.Count})";

    public bool CanAddCleanupPlan => CleanupPlans.Count < AutomationSettingsNormalizer.MaxCleanupPlans;

    public bool HasNoCleanupPlans => CleanupPlans.Count == 0;

    public bool HasNoCustomTasks => CustomTaskTimers.Count == 0;

    /// <summary>A timer could not be kept because the settings already hold the most they allow.</summary>
    [ObservableProperty]
    private bool customTaskTimerCapReached;

    public bool HasNoStartupPins => StartupPins.Count == 0;

    public bool HasNoListedPrograms => ListedPrograms.Count == 0;

    public bool HasNoExcludedPrograms => ExcludedPrograms.Count == 0;

    /// <summary>"All sources" or "N sources", the title of the source list's expander.</summary>
    public string AutoUpdateSourcesSummary
    {
        get
        {
            var chosen = _settings.Current.Automation.Update.SourceIds.Count;
            return chosen == 0
                ? Loc["AutoUpdateSourcesAll"]
                : string.Format(Loc["AutoUpdateSourcesCount"], chosen);
        }
    }

    /// <summary>True while the service is being removed (the Windows prompt is open): the switch waits, so a second click cannot leave the setting on with the service gone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceSwitchEnabled))]
    private bool _serviceChangeBusy;

    public bool ServiceSwitchEnabled => !ServiceChangeBusy;

    /// <summary>The service switch is offered: background tasks are on and this is a per-machine install.</summary>
    public bool ShowServiceRow => BackgroundTasks && (_links?.ServiceOffered?.Invoke() ?? false);

    /// <summary>Admin updates have no way to run: auto update is on but the service is not offered or not switched on.</summary>
    public bool ShowAutoUpdateAdminNote => AutoUpdateEnabled && !(ShowServiceRow && UseService);

    public bool ShowBackgroundOffHint => !BackgroundTasks;

    /// <summary>The Task Scheduler refused the tasks; scheduled runs then only happen while the app is open.</summary>
    public bool ShowBackgroundFailed => BackgroundTasks && !string.IsNullOrEmpty(AutomationError);

    public bool ShowPortableHint => BackgroundTasks && AppPaths.IsPortable;

    /// <summary>Nothing runs in the background: the scan schedule only works while the app is open.</summary>
    public bool ShowScanNotRunningHint =>
        ScanSchedule is { Kind: not ScheduleKind.Off } && !BackgroundTasks && !CloseToTray && !AutostartEnabled;

    /// <summary>Connects the page to the running app (task sync, service, last runs). Called once by the window's owner.</summary>
    internal void AttachAutomation(SettingsAutomationLinks links)
    {
        DetachAutomation();
        _links = links;
        _statusSubscription = links.SubscribeStatus?.Invoke(() => OnUi(RefreshAutomationStatus));
        RefreshAutomationStatus();
        RebuildScheduleTexts();
        OnPropertyChanged(nameof(ShowServiceRow));
        OnPropertyChanged(nameof(ShowAutoUpdateAdminNote));
        RebuildPins();
    }

    /// <summary>Stops listening to the app's status events; called when the window closes.</summary>
    internal void DetachAutomation()
    {
        _statusSubscription?.Dispose();
        _statusSubscription = null;
    }

    private CleanupProfileStore CleanupProfiles => _cleanupProfiles ??= new CleanupProfileStore(_settings, _logging);

    private CustomCleanupTaskStore CustomTasks => _customTasks ??= new CustomCleanupTaskStore(_settings, _logging);

    private static void OnUi(Action action)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(action);
        else
            action();
    }

    private void RefreshAutomationStatus()
    {
        AutomationError = _links?.LastError?.Invoke();
        ServiceConfigPending = _links?.ConfigPending?.Invoke() ?? false;
    }

    /// <summary>Reads every value of the page from the settings object. Used when the window opens and after a factory reset.</summary>
    private void LoadAutomation()
    {
        var automation = _settings.Current.Automation;
        _loadingAutomation = true;
        try
        {
            BackgroundTasks = automation.BackgroundTasks;
            UseService = automation.UseService;
            OnlyOnAc = automation.Conditions.OnlyOnAc;
            RespectMetered = automation.Conditions.RespectMetered;
            QuietWhileBusy = automation.Conditions.QuietWhileBusy;
            StartupDelayMinutes = NearestStartupDelay(automation.StartupDelayMinutes);

            ScanSchedule = NewSchedule(automation.ScanSchedule, "scan");
            AutoUpdateSchedule = NewSchedule(automation.Update.Schedule, "update");
            AutoUpdateEnabled = automation.Update.Enabled;
            AutoUpdateMode = automation.Update.Mode;
            AutoUpdateOnlyListed = automation.Update.OnlyListed;
            SkipRunning = automation.Update.SkipRunning;
            OnlyCritical = automation.Update.OnlyCritical;

            RebuildListed();
            RebuildExcluded();
            RebuildSources();
            RebuildProfileChoices();
            RebuildPlans();
            RebuildTimers();
            RebuildPins();
        }
        finally
        {
            _loadingAutomation = false;
        }

        RefreshAutomationStatus();
        RaiseAutomationHints();
    }

    /// <summary>The offered start delay closest to the stored one, so a hand-edited value still shows.</summary>
    private int NearestStartupDelay(int minutes) =>
        StartupDelayOptions.Select(o => o.Value).OrderBy(value => Math.Abs(value - minutes)).First();

    private AutomationScheduleViewModel NewSchedule(AutomationSchedule model, string jobId) =>
        new(model, OnScheduleEdited, () => _links?.LastRun?.Invoke(jobId));

    private void OnScheduleEdited()
    {
        if (_loadingAutomation)
            return;

        Persist();
        RaiseAutomationHints();
    }

    private void RaiseAutomationHints()
    {
        OnPropertyChanged(nameof(ShowServiceRow));
        OnPropertyChanged(nameof(ShowAutoUpdateAdminNote));
        OnPropertyChanged(nameof(ShowBackgroundOffHint));
        OnPropertyChanged(nameof(ShowBackgroundFailed));
        OnPropertyChanged(nameof(ShowPortableHint));
        OnPropertyChanged(nameof(ShowScanNotRunningHint));
    }

    partial void OnBackgroundTasksChanged(bool value)
    {
        RaiseAutomationHints();
        if (_loadingAutomation)
            return;

        Apply(s => s.Automation.BackgroundTasks = value);
        _ = SyncBackgroundNowAsync();
    }

    private async Task SyncBackgroundNowAsync()
    {
        if (_links?.SyncNow is not { } sync)
            return;

        try
        {
            await sync();
        }
        catch (Exception ex)
        {
            _logging.Error("Background task sync from the settings failed", ex);
        }

        RefreshAutomationStatus();
    }

    partial void OnAutomationErrorChanged(string? value) => OnPropertyChanged(nameof(ShowBackgroundFailed));

    partial void OnScanScheduleChanged(AutomationScheduleViewModel value) => OnPropertyChanged(nameof(ShowScanNotRunningHint));

    partial void OnUseServiceChanged(bool value)
    {
        if (_loadingAutomation)
            return;

        if (ServiceChangeBusy)
        {
            // A removal waits for its prompt: a toggle meanwhile is taken back (the switch is disabled, this covers keyboard and automation).
            _loadingAutomation = true;
            try
            {
                UseService = !value;
            }
            finally
            {
                _loadingAutomation = false;
            }

            return;
        }

        // Asked before the setting changes: turning it off makes the route fall back, and then nothing is left to remove.
        var removeNow = !value && (_links?.ServiceRouteActive?.Invoke() ?? false) && _links.RemoveService is not null;
        Apply(s => s.Automation.UseService = value);
        if (removeNow)
            _ = RemoveServiceAsync();
    }

    private async Task RemoveServiceAsync()
    {
        var removed = false;
        ServiceChangeBusy = true;
        try
        {
            removed = await _links!.RemoveService!();
        }
        catch (Exception ex)
        {
            _logging.Error("Removing the background service from the settings failed", ex);
        }
        finally
        {
            ServiceChangeBusy = false;
        }

        // Declined or failed: the service is still there, so the switch says so. The setup told the user why.
        if (!removed)
            UseService = true;
    }

    partial void OnOnlyOnAcChanged(bool value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.Conditions.OnlyOnAc = value);
    }

    partial void OnRespectMeteredChanged(bool value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.Conditions.RespectMetered = value);
    }

    partial void OnQuietWhileBusyChanged(bool value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.Conditions.QuietWhileBusy = value);
    }

    partial void OnStartupDelayMinutesChanged(int value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.StartupDelayMinutes = value);
    }

    partial void OnAutoUpdateEnabledChanged(bool value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.Update.Enabled = value);
    }

    partial void OnAutoUpdateModeChanged(AutomationMode value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.Update.Mode = value);
    }

    partial void OnAutoUpdateOnlyListedChanged(bool value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.Update.OnlyListed = value);
    }

    partial void OnSkipRunningChanged(bool value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.Update.SkipRunning = value);
    }

    partial void OnOnlyCriticalChanged(bool value)
    {
        if (!_loadingAutomation)
            Apply(s => s.Automation.Update.OnlyCritical = value);
    }

    [RelayCommand]
    private async Task ApplyServiceConfigAsync()
    {
        if (_links?.PushConfig is not { } push)
            return;

        try
        {
            await push();
        }
        catch (Exception ex)
        {
            _logging.Error("Pushing the service config from the settings failed", ex);
        }

        RefreshAutomationStatus();
    }

    // --- automatic update: lists and sources ---

    private string PackageName(string key) => _ignoredPackageNames.GetValueOrDefault(key) ?? key;

    private void RebuildListed()
    {
        ListedPrograms.Clear();
        foreach (var key in _settings.Current.Automation.Update.ListedKeys)
            ListedPrograms.Add(new PackageKeyRow(key, PackageName(key), ReleaseListed));

        OnPropertyChanged(nameof(HasNoListedPrograms));
    }

    private void RebuildExcluded()
    {
        ExcludedPrograms.Clear();
        foreach (var key in _settings.Current.Automation.Update.ExcludedKeys)
            ExcludedPrograms.Add(new PackageKeyRow(key, PackageName(key), ReleaseExcluded));

        OnPropertyChanged(nameof(HasNoExcludedPrograms));
    }

    private static bool SameKey(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Takes a program off the "never automatically" list.</summary>
    [RelayCommand]
    private void ReleaseExcluded(string key)
    {
        Apply(s => s.Automation.Update.ExcludedKeys.RemoveAll(k => SameKey(k, key)));
        RebuildExcluded();
    }

    /// <summary>Takes a program off the list an "only my list" run is limited to.</summary>
    [RelayCommand]
    private void ReleaseListed(string key)
    {
        Apply(s => s.Automation.Update.ListedKeys.RemoveAll(k => SameKey(k, key)));
        RebuildListed();
    }

    private void RebuildSources()
    {
        var chosen = _settings.Current.Automation.Update.SourceIds;
        AutoUpdateSources.Clear();
        foreach (var toggle in SourceToggles)
        {
            var isChecked = chosen.Count == 0 || chosen.Contains(toggle.Id, StringComparer.Ordinal);
            AutoUpdateSources.Add(new AutoUpdateSourceToggle(toggle.Id, isChecked, OnAutoUpdateSourceChanged));
        }

        OnPropertyChanged(nameof(AutoUpdateSourcesSummary));
    }

    private void OnAutoUpdateSourceChanged(string id, bool isChecked)
    {
        if (_loadingAutomation)
            return;

        var checkedIds = AutoUpdateSources.Where(t => t.IsChecked).Select(t => t.Id).ToList();

        // Every source or none ticked both mean "all sources", stored as the empty list.
        var all = checkedIds.Count == 0 || checkedIds.Count == AutoUpdateSources.Count;
        Apply(s =>
        {
            s.Automation.Update.SourceIds.Clear();
            if (!all)
                s.Automation.Update.SourceIds.AddRange(checkedIds);
        });

        if (all)
        {
            foreach (var toggle in AutoUpdateSources)
                toggle.SetSilently(true);
        }

        OnPropertyChanged(nameof(AutoUpdateSourcesSummary));
    }

    // --- cleanup plans ---

    private void RebuildProfileChoices()
    {
        CleanupProfileChoices.Clear();
        try
        {
            foreach (var profile in CleanupProfiles.All())
                CleanupProfileChoices.Add(new CleanupProfileOption(profile.Id, profile.Name, CleanupProfileIds.IsBuiltIn(profile.Id)));
        }
        catch (Exception ex)
        {
            // The list is a convenience: a broken profile list leaves the plans with their stored ids.
            _logging.Error("Settings: the cleanup profiles could not be listed.", ex);
        }
    }

    private bool ProfileExists(string id) => CleanupProfileChoices.Any(o => string.Equals(o.Id, id, StringComparison.Ordinal));

    private void RebuildPlans()
    {
        CleanupPlans.Clear();
        foreach (var plan in _settings.Current.Automation.CleanupPlans)
            CleanupPlans.Add(NewPlanViewModel(plan));

        RaisePlanState();
    }

    private CleanupPlanViewModel NewPlanViewModel(CleanupPlan plan)
    {
        var schedule = NewSchedule(plan.Schedule, "cleanup-" + plan.Id);
        return new CleanupPlanViewModel(plan, schedule, OnPlanEdited, ProfileExists, RemovePlan, EditPlanProfile);
    }

    private void OnPlanEdited()
    {
        if (!_loadingAutomation)
            Persist();
    }

    private void RaisePlanState()
    {
        OnPropertyChanged(nameof(CanAddCleanupPlan));
        OnPropertyChanged(nameof(HasNoCleanupPlans));
        AddCleanupPlanCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Adds a weekly plan for the standard profile (at most ten).</summary>
    [RelayCommand(CanExecute = nameof(CanAddCleanupPlan))]
    private void AddCleanupPlan()
    {
        if (!CanAddCleanupPlan)
            return;

        var plan = new CleanupPlan
        {
            ProfileId = CleanupProfileChoices.FirstOrDefault()?.Id ?? CleanupProfileIds.Standard,
        };
        Apply(s => s.Automation.CleanupPlans.Add(plan));
        CleanupPlans.Add(NewPlanViewModel(plan));
        RaisePlanState();
    }

    private void RemovePlan(CleanupPlanViewModel viewModel)
    {
        if (!ConfirmPlanRemoval())
            return;

        Apply(s => s.Automation.CleanupPlans.Remove(viewModel.Plan));
        CleanupPlans.Remove(viewModel);
        RaisePlanState();
    }

    private void EditPlanProfile(CleanupPlanViewModel viewModel) =>
        OpenCleanupProfile?.Invoke(viewModel.ProfileId ?? string.Empty);

    // --- the user's own tasks ---

    private void RebuildTimers()
    {
        CustomTaskTimers.Clear();
        CustomTaskTimerCapReached = false;
        var stored = _settings.Current.Automation.CustomTaskTimers;
        IReadOnlyList<CustomCleanupTask> tasks;
        try
        {
            tasks = CustomTasks.All();
        }
        catch (Exception ex)
        {
            _logging.Error("Settings: the own cleanup tasks could not be listed.", ex);
            tasks = [];
        }

        foreach (var task in tasks.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = task.Id.ToString();
            var timer = stored.Find(t => string.Equals(t.TaskId, id, StringComparison.OrdinalIgnoreCase))
                ?? new CustomTaskTimer { TaskId = id };
            CustomTaskTimers.Add(NewTimerViewModel(timer, task.Name, missing: false));
        }

        // A timer whose task was deleted stays visible, so it can be removed instead of lingering unseen.
        foreach (var timer in stored.Where(t => !tasks.Any(task => string.Equals(task.Id.ToString(), t.TaskId, StringComparison.OrdinalIgnoreCase))))
            CustomTaskTimers.Add(NewTimerViewModel(timer, Loc["CustomTaskMissing"], missing: true));

        OnPropertyChanged(nameof(HasNoCustomTasks));
        OnPropertyChanged(nameof(CustomTaskTimersHeader));
    }

    private CustomTaskTimerViewModel NewTimerViewModel(CustomTaskTimer timer, string name, bool missing)
    {
        CustomTaskTimerViewModel? viewModel = null;
        var schedule = new AutomationScheduleViewModel(
            timer.Schedule, () => viewModel?.Touched(), () => _links?.LastRun?.Invoke("task-" + timer.TaskId));
        viewModel = new CustomTaskTimerViewModel(timer, name, missing, schedule, StoreTimer, OnPlanEdited, RemoveTimer);
        return viewModel;
    }

    private void StoreTimer(CustomTaskTimer timer)
    {
        if (_loadingAutomation)
            return;

        var stored = _settings.Current.Automation.CustomTaskTimers;
        if (stored.Contains(timer))
            return;

        // The limit holds in the settings too; a timer past it is not kept, so the page says so instead of looking saved.
        if (stored.Count >= AutomationSettingsNormalizer.MaxCustomTaskTimers)
        {
            CustomTaskTimerCapReached = true;
            return;
        }

        Apply(s => s.Automation.CustomTaskTimers.Add(timer));
    }

    private void RemoveTimer(CustomTaskTimerViewModel viewModel)
    {
        Apply(s => s.Automation.CustomTaskTimers.Remove(viewModel.Timer));
        CustomTaskTimers.Remove(viewModel);
        CustomTaskTimerCapReached = false;
        OnPropertyChanged(nameof(HasNoCustomTasks));
        OnPropertyChanged(nameof(CustomTaskTimersHeader));
    }

    // --- programs kept off at startup ---

    private static string PinKey(StartupPin pin) => pin.Location + "|" + pin.Name;

    private void RebuildPins()
    {
        StartupPins.Clear();
        FirstStartupPins.Clear();
        MoreStartupPins.Clear();
        foreach (var pin in _settings.Current.StartupManager.Pins)
        {
            var key = PinKey(pin);
            var row = new StartupPinRow(key, pin.Name, _links?.GuardCount?.Invoke(key) ?? 0, ReleasePin);
            StartupPins.Add(row);
            (StartupPins.Count <= VisibleStartupPins ? FirstStartupPins : MoreStartupPins).Add(row);
        }

        OnPropertyChanged(nameof(HasNoStartupPins));
        OnPropertyChanged(nameof(HasMoreStartupPins));
        OnPropertyChanged(nameof(MoreStartupPinsText));
    }

    /// <summary>Stops keeping a program off at startup.</summary>
    [RelayCommand]
    private void ReleasePin(string key)
    {
        Apply(s => s.StartupManager.Pins.RemoveAll(pin => string.Equals(PinKey(pin), key, StringComparison.Ordinal)));
        RebuildPins();
    }

    // --- language ---

    /// <summary>Re-raises the texts of the page that come from the resources or the calendar, after a language switch.</summary>
    private void RefreshAutomationLocalization()
    {
        foreach (var option in StartupDelayOptions)
            option.RefreshDisplay();
        foreach (var option in ModeOptions)
            option.RefreshDisplay();
        foreach (var option in ScopeOptions)
            option.RefreshDisplay();
        foreach (var toggle in AutoUpdateSources)
            toggle.RefreshDisplay();
        foreach (var pin in StartupPins)
            pin.RefreshDisplay();

        RebuildScheduleTexts();
        OnPropertyChanged(nameof(AutoUpdateSourcesSummary));
        OnPropertyChanged(nameof(MoreStartupPinsText));
        OnPropertyChanged(nameof(CustomTaskTimersHeader));

        // The built-in profile names are words of the current language.
        _loadingAutomation = true;
        try
        {
            RebuildProfileChoices();
            foreach (var plan in CleanupPlans)
                plan.RefreshProfileState();
        }
        finally
        {
            _loadingAutomation = false;
        }
    }

    private void RebuildScheduleTexts()
    {
        ScanSchedule?.RefreshLocalization();
        AutoUpdateSchedule?.RefreshLocalization();
        foreach (var plan in CleanupPlans)
            plan.Schedule.RefreshLocalization();
        foreach (var timer in CustomTaskTimers)
            timer.Schedule.RefreshLocalization();
    }
}
