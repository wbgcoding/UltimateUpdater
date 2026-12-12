using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>Backs the cleanup dialog. The scan starts when the window opens and streams each target's figure onto its row; the ring shows the selected share and turns into a progress ring while cleaning. Nothing is deleted without the explicit second confirmation, and there is no automatic cleanup.</summary>
public partial class CleanupViewModel : ObservableObject
{
    private readonly CleanupService _service;
    private readonly LoggingService _logging;
    private readonly SettingsService _settings;

    /// <summary>For the window, which remembers its size and place there.</summary>
    internal SettingsService Settings => _settings;

    /// <summary>For the window's code-behind, which hands paths to <see cref="UriLauncher"/> and needs somewhere to record a refusal.</summary>
    internal LoggingService Logging => _logging;
    private CancellationTokenSource? _scanCts;

    /// <summary>The running scan itself, not only its cancellation source: a run must wait for the scan to stop touching <see cref="Items"/> (see <see cref="CleanupViewModel.AwaitScanUnwindAsync"/>).</summary>
    private Task? _scanTask;

    private CancellationTokenSource? _cleanCts;

    /// <summary>Holds the run between files. Shared with the elevated helper through <see cref="_cleanJob"/>, so Pause holds both halves.</summary>
    private readonly PauseGate _pause = new();

    /// <summary>The elevated halves of the current run, so Pause and Stop reach them. A list because several targets can be in flight at once.</summary>
    private readonly List<ElevatedJobHandle> _cleanJobs = [];

    /// <summary>The app-wide elevated helper, shared with installing, so this dialog raises no prompt of its own.</summary>
    private readonly ElevatedHost? _elevated;

    /// <summary>Running since this dialog started opening, so <see cref="LogFirstFrame"/> can report how long the window took, catalogue load included.</summary>
    private readonly System.Diagnostics.Stopwatch _openStopwatch = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>The thread this view model was constructed on, deliberately not <see cref="_dispatcher"/>'s fallback: <see cref="CleanupItemViewModel"/> creates a <see cref="System.Windows.Data.ListCollectionView"/> tied to the dispatcher current at construction, and later mutations must come from that same one.</summary>
    private readonly System.Windows.Threading.Dispatcher _catalogDispatcher =
        System.Windows.Threading.Dispatcher.CurrentDispatcher;

    /// <summary>Defaults to the real <see cref="CleanupCatalog.Build"/>; a test overrides it to prove <see cref="LoadCatalogAsync"/> survives a failing catalogue.</summary>
    private readonly Func<Action<string>?, IReadOnlyList<CleanupTarget>> _catalogBuilder;

    /// <summary>The UI thread; elevated replies arrive on the pipe reader thread and must be marshalled before touching a bound property.</summary>
    private readonly System.Windows.Threading.Dispatcher _dispatcher =
        System.Windows.Application.Current?.Dispatcher
        ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;

    public LocalizationService Loc => LocalizationService.Instance;

    private IReadOnlyList<CleanupItemViewModel> items = [];

    /// <summary>Empty until <see cref="CatalogReadyTask"/> finishes; see that property's own comment.</summary>
    public IReadOnlyList<CleanupItemViewModel> Items
    {
        get => items;
        private set
        {
            items = value;
            OnPropertyChanged();
            OnHiddenCategoriesChanged();
        }
    }

    /// <summary>True from construction until the catalogue has been built; the window shows a loading state meanwhile.</summary>
    [ObservableProperty]
    private bool isCatalogLoading = true;

    /// <summary>True when the whole background catalogue build failed: the window shows a plain error instead of loading forever, and <see cref="Items"/> and <see cref="Groups"/> stay empty.</summary>
    [ObservableProperty]
    private bool catalogLoadFailed;

    /// <summary>Completes once <see cref="Items"/> and <see cref="Groups"/> are populated. Building the catalogue walks every drive through WMI and checks many folders, so it stays off the UI thread and out of the constructor. A test checks that <see cref="Items"/> is still empty right after construction; awaiting this task is the seam for everything else.</summary>
    public Task CatalogReadyTask { get; }

    private IReadOnlyList<CleanupGroupViewModel> groups = [];

    /// <summary>The dialog's sections: <see cref="Items"/> grouped for display. Empty until <see cref="CatalogReadyTask"/> finishes.</summary>
    public IReadOnlyList<CleanupGroupViewModel> Groups
    {
        get => groups;
        private set { groups = value; OnPropertyChanged(); }
    }

    private readonly CleanupHistoryService _cleanupHistory;

    /// <summary>The user's custom tasks, shown as the last section; null in a view model without them (the unattended runner builds none).</summary>
    private readonly CustomCleanupTaskStore? _customTasks;

    /// <summary>The app's own install and uninstall history; a run that quarantined leftover folders adds a line there so the folders can be restored from it. Null where there is none (tests, the unattended runner without one).</summary>
    private readonly Services.App.HistoryService? _appHistory;

    public CleanupViewModel(
        CleanupService service, LoggingService logging, SettingsService settings, ElevatedHost? elevated = null,
        CleanupHistoryService? history = null, Func<Action<string>?, IReadOnlyList<CleanupTarget>>? catalogBuilder = null,
        CustomCleanupTaskStore? customTasks = null, Services.App.HistoryService? appHistory = null)
    {
        _customTasks = customTasks;
        _appHistory = appHistory;
        _service = service;
        service.UninstallHost ??= elevated;
        _logging = logging;
        _settings = settings;
        _elevated = elevated;
        _cleanupHistory = history ?? new CleanupHistoryService(logging);
        _catalogBuilder = catalogBuilder ?? (warn => CleanupCatalog.Build(warn));

        // The system drive's free space at open; the affected set widens once rows are ticked.
        RefreshDriveFree();

        CatalogReadyTask = LoadCatalogAsync();
        if (_customTasks is not null)
            _customTasks.Changed += OnCustomTasksChanged;

        foreach (var entry in _cleanupHistory.Load())
            History.Add(new CleanupHistoryRowViewModel(entry, RemoveHistoryEntry, RestoreFromHistoryAsync, RestoreBackupExists));

        // A row measured while the catalogue loaded may already have built the estimator from an empty history.
        _durationEstimator = null;

        // Runs only while a cleanup does (started/stopped by RunCleanupAsync); an idle dialog owns no timer.
        _entryProgressTimer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        _entryProgressTimer.Tick += (_, _) =>
        {
            FlushEntryProgress();
            RefreshElapsed();
        };

        // Subscribed before the catalogue exists: a helper starting or stopping while LoadCatalogAsync runs must still be reflected once Items is populated.
        if (_elevated is not null)
        {
            _elevated.StateChanged += OnElevatedStateChanged;
            _elevated.BeforePrompt += OnElevationPromptShown;
            _elevated.PromptEnded += OnElevationPromptEnded;
        }
    }

    /// <summary>Fetches the catalogue's raw data on a background thread, then wraps it into view models on the thread this view model was constructed on: <see cref="CleanupItemViewModel"/> creates a <see cref="System.Windows.Data.ListCollectionView"/> bound to the current dispatcher, which refuses later mutations from another. <c>InvokeAsync</c> queues the work, so a test without a message loop can observe it by pumping a nested frame (see <c>WpfHarness.WaitForCleanupCatalog</c>).</summary>
    private async Task LoadCatalogAsync()
    {
        try
        {
            // A builder that ignores the user's ages (a test's own list) still gets them applied; the real catalogue already has them.
            var ages = new Dictionary<string, int>(_settings.Current.CleanupMinFileAgeHours, StringComparer.Ordinal);
            var (builtTargets, optimized) = await Task.Run(() =>
            {
                var built = CleanupMinFileAge.ApplyAll(_catalogBuilder(_logging.Warn), ages);
                return (built, ReadLastOptimized(built));
            });

            // The user's own tasks follow the built-in rows; they are never part of the catalogue the worker and the unattended runs use.
            var targets = _customTasks is null
                ? builtTargets
                : [.. builtTargets, .. CleanupCatalog.CustomTaskTargets(_customTasks.All())];

            await _catalogDispatcher.InvokeAsync(() =>
            {
                var (builtItems, builtGroups) = BuildItemsAndGroups(targets);
                ApplyLastOptimized(builtItems, optimized);
                Items = builtItems;
                Groups = builtGroups;
                IsCatalogLoading = false;

                // A row's "needs admin" mark must reflect what is already true when the catalogue appears: the helper may have been started earlier by an install.
                SetElevationHints(show: !HasElevationAvailable());

                MigrateLegacySelection(builtTargets);
                InitializeExpansion();
                InitializeSort();
                InitializeProfiles();
            }).Task;
        }
        catch (Exception ex)
        {
            // One unreadable drive is handled inside the catalogue build; anything reaching here is broader and would fault this task, which the window's Loaded handler awaits unguarded and would re-throw on the dispatcher. Never rethrow: the dialog shows a plain error.
            _logging.Error("Cleanup: the catalogue could not be built.", ex);

            await _catalogDispatcher.InvokeAsync(() =>
            {
                IsCatalogLoading = false;
                CatalogLoadFailed = true;
            }).Task;
        }
    }

    /// <summary>When Windows last optimised each drive of the optimise rows, read on the background thread; a drive without a record maps to null, a failed read leaves the drive out so its row says nothing.</summary>
    private Dictionary<string, DateTime?> ReadLastOptimized(IReadOnlyList<CleanupTarget> targets)
    {
        var result = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
        foreach (var target in targets.Where(t => t.Kind == CleanupKind.Defragmentation && t.DriveLetter is { Length: > 0 }))
        {
            try
            {
                result[target.Id] = DriveOptimizationHistory.Reader(target.DriveLetter![0]);
            }
            catch (Exception ex)
            {
                _logging.Warn($"Cleanup: the last drive optimisation could not be read: {ex.Message}");
            }
        }

        return result;
    }

    private void ApplyLastOptimized(IEnumerable<CleanupItemViewModel> items, Dictionary<string, DateTime?> optimized)
    {
        var now = Clock();
        foreach (var item in items)
        {
            if (optimized.TryGetValue(item.Target.Id, out var at))
                item.ApplyLastOptimized(at, now);
        }
    }

    /// <summary>Once per settings file: keeps a custom selection saved by an older version as a profile. Runs after the rows exist and before the picker applies the last used profile (the migrated one), and never fails the catalogue: a problem here is logged and the migration simply tries again next time.</summary>
    private void MigrateLegacySelection(IReadOnlyList<CleanupTarget> targets)
    {
        try
        {
            new CleanupProfileStore(_settings, _logging).MigrateLegacySelection(targets);
        }
        catch (Exception ex)
        {
            _logging.Error("Cleanup: the saved selection could not be kept as a profile.", ex);
        }
    }

    private (IReadOnlyList<CleanupItemViewModel> Items, IReadOnlyList<CleanupGroupViewModel> Groups) BuildItemsAndGroups(
        IReadOnlyList<CleanupTarget> targets)
    {
        var built = targets.Select(CreateItem).ToList();

        // Fixed once and never rebuilt, in a stable order, so an Expander the user opened never resets while a scan fills in figures.
        var builtGroups = CleanupGroups.Order
            .Select(key => new CleanupGroupViewModel(
                key, built.Where(i => CleanupGroups.For(i.Target) == key).ToList(),
                key == CleanupGroupKey.Registry ? () => _settings.Current.RegistryCleanup : null,
                key == CleanupGroupKey.Registry ? _logging : null,
                WillSkipForMissingAdmin))
            .Where(group => group.Items.Count > 0 || group.KeepsWhenEmpty && _customTasks is not null)
            .ToList();

        foreach (var group in builtGroups)
        {
            group.RescanCommand = RescanGroupCommand;
            group.AddTaskCommand = AddCustomTaskCommand;
        }

        return (built, builtGroups);
    }

    /// <summary>One row with its commands wired; shared by the first build and by the custom tasks section when a task is added or changed.</summary>
    private CleanupItemViewModel CreateItem(CleanupTarget target)
    {
        var item = new CleanupItemViewModel(
            target, RefreshTotals, PermanentlyExcludePath,
            target.Kind == CleanupKind.RecycleBin ? _settings.Current.CleanupRecycleBinMinAgeDays : 0,
            target.Kind == CleanupKind.RecycleBin ? OnRecycleBinMinAgeDaysChanged : null);

        if (item.IsComponentCleanup)
            item.ComponentStoreHost = this;

        item.RescanCommand = RescanItemCommand;
        item.MeasureWithAdminCommand = MeasureWithAdminCommand;
        item.MinFileAgeChanged = OnMinFileAgeChanged;
        item.EditCommand = EditCustomTaskCommand;
        item.DeleteCommand = DeleteCustomTaskCommand;
        return item;
    }

    /// <summary>True once admin rights are available: the process is elevated or the app-wide helper is connected. Read live so a helper started or lost after the dialog opened is reflected.</summary>
    private bool HasElevationAvailable() => ElevationService.IsElevated || (_elevated?.IsRunning ?? false);

    /// <summary>Fires on whatever thread noticed the helper start or stop (see <see cref="ElevatedHost.StateChanged"/>). Posted, never waited on: the pipe thread must not block against a UI thread that is itself waiting on that pipe, as at app exit.</summary>
    private void OnElevatedStateChanged() =>
        _dispatcher.BeginInvoke(() =>
        {
            SetElevationHints(show: !HasElevationAvailable());

            // Rights that arrive mid-session (an admin install started the helper): measure what they unlock now, quietly.
            if (HasElevationAvailable())
            {
                StartQuietComponentStoreAnalysis();
                StartLateMeasuring();
            }
        });

    /// <summary>One elevated job's Pause/Resume failing (a dead pipe, a job just ended) must not stop the rest of the batch; logged, never thrown.</summary>
    private async Task TryAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _logging.Warn($"Cleanup: telling an elevated job to pause/resume failed: {ex.Message}");
        }
    }

    /// <summary>The language changed. This view model outlives its window on purpose, so it re-reads its own texts, which it builds in code, plus those of the areas and history rows.</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SelectedOfFoundText));
        OnPropertyChanged(nameof(FileCountText));
        OnPropertyChanged(nameof(EstimatedDurationText));
        OnPropertyChanged(nameof(TopAreas));
        OnPropertyChanged(nameof(FreeSpaceNowText));
        OnPropertyChanged(nameof(OtherDriveLines));
        OnPropertyChanged(nameof(MoreDrivesText));
        RaiseRealGain();
        OnPropertyChanged(nameof(LastCleanupText));
        OnPropertyChanged(nameof(EmptyCountText));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(SkippedText));
        OnPropertyChanged(nameof(StoppingRepairText));
        OnPropertyChanged(nameof(HistoryEmptyText));
        OnPropertyChanged(nameof(DoneCountText));
        RefreshStatusText();
        OnPropertyChanged(nameof(ElapsedText));
        OnPropertyChanged(nameof(StatusFreedText));
        OnPropertyChanged(nameof(HistoryEmptyOverviewText));
        OnPropertyChanged(nameof(RestorePointText));
        OnPropertyChanged(nameof(MeasuredAtText));
        OnPropertyChanged(nameof(ShowAllCategoriesText));
        OnPropertyChanged(nameof(DriveCaptionText));
        OnPropertyChanged(nameof(ComponentStoreSizeText));
        OnPropertyChanged(nameof(ComponentStoreRecommendedText));
        OnPropertyChanged(nameof(LastDoneText));
        OnPropertyChanged(nameof(AreaOfTotalText));
        OnPropertyChanged(nameof(FreedText));
        OnPropertyChanged(nameof(LiveFreedText));
        OnPropertyChanged(nameof(CopyReportTooltip));

        foreach (var item in Items)
            item.RefreshLocalizedText();

        foreach (var group in Groups)
            group.RefreshLocalizedText();

        foreach (var entry in History)
            entry.RefreshLocalizedText();

        // The category names and the run-count sentence read localized text on every get; re-raising is enough.
        RaiseHistoryOverviewChanged();

        // The built-in profiles are named in the current language.
        if (ProfileOptions.Count > 0)
            RebuildProfileOptions(SelectedProfile?.Id ?? CleanupProfileIds.Standard);
    }

    /// <summary>The dialog is closing, but closing cancels nothing. The elevated helper stays; it belongs to the app.</summary>
    public void WindowClosed()
    {
        // A run carries on behind the closed dialog and costs nothing extra: there is nothing to mark up while nobody can see it.
        IsWindowVisible = false;
        _windowAttached = false;

        // Deliberately not unsubscribed from the elevated helper here: a still-busy instance is reused for the next window, which would otherwise be deaf to the helper starting or stopping. WindowAttached() re-subscribes idempotently; only Discard() unsubscribes for good.

        // What was ticked is not remembered: the picker's last used profile is what the next window opens with.
    }

    /// <summary>Ends a measuring pass for good; used when this view model is being replaced outright.</summary>
    public void CancelScan() => _scanCts?.Cancel();

    /// <summary>True between <see cref="WindowAttached"/> and the window closing. Read by scans as each target starts: with no window a scan runs in background thread mode, with one at normal priority.</summary>
    private volatile bool _windowAttached;

    /// <summary>Re-subscribes to the helper's state changes when a window attaches. Idempotent (unsubscribes first), so a reopened window on a reused instance (see <see cref="WindowClosed"/>) never ends up with two handlers.</summary>
    internal void WindowAttached()
    {
        _windowAttached = true;

        // A reused instance would otherwise time the reopened window from the first open.
        _openStopwatch.Restart();

        if (_elevated is null)
            return;

        _elevated.StateChanged -= OnElevatedStateChanged;
        _elevated.StateChanged += OnElevatedStateChanged;
    }

    /// <summary>Called only when this instance is discarded for good, never merely because its window closed: the session-lifetime helper would otherwise keep calling into an unreachable instance and keep it alive.</summary>
    internal void Discard()
    {
        _windowAttached = false;
        if (_customTasks is not null)
            _customTasks.Changed -= OnCustomTasksChanged;

        if (_elevated is not null)
        {
            _elevated.StateChanged -= OnElevatedStateChanged;
            _elevated.BeforePrompt -= OnElevationPromptShown;
            _elevated.PromptEnded -= OnElevationPromptEnded;
        }
    }

    /// <summary>True while this view model still has work of its own and must not be replaced; the component store analysis counts, so reopening reuses the instance that owns the running DISM call.</summary>
    public bool IsBusy => IsScanning || IsCleaning || IsAnalyzingComponentStore || _runClaimed;

    /// <summary>"Last restore point: {date}", or the "none yet" line; the same read-back <see cref="InstallPreflightWindow"/> shows.</summary>
    public string RestorePointText => RestorePointThrottle.DescribeLastCreated(_logging);

    /// <summary>Test seam: replaces the real rstrui.exe launch so a test never pops a live system dialog.</summary>
    internal Action? OpenRestorePointDialogOverride { get; set; }

    /// <summary>Opens Windows' own "Create a restore point" dialog (System32\rstrui.exe by full path, never through %PATH%).</summary>
    [RelayCommand]
    private void OpenRestorePointDialog()
    {
        if (OpenRestorePointDialogOverride is not null)
        {
            OpenRestorePointDialogOverride();
            return;
        }

        RestorePointService.OpenWindowsDialog(_logging);
    }

    /// <summary>Set by whoever shows the window to open the settings where automatic cleanups are planned; null hides the title row button.</summary>
    internal Action? OpenAutoCleanupSettings { get; set; }

    /// <summary>True when the title row button has somewhere to go.</summary>
    public bool CanOpenAutomation => OpenAutoCleanupSettings is not null;

    /// <summary>Opens the automatic cleanup settings through the injected action.</summary>
    [RelayCommand]
    private void OpenAutomation() => OpenAutoCleanupSettings?.Invoke();

    /// <summary>Called by the window's first-rendered-frame event; logs how long the whole open took, catalogue load included.</summary>
    internal void LogFirstFrame() =>
        _logging.Info($"cleanup window first frame after {OpenElapsedMilliseconds} ms");

    internal long OpenElapsedMilliseconds => _openStopwatch.ElapsedMilliseconds;
}
