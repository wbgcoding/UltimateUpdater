using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater;

public partial class App : Application
{
    private const string TrayArgument = "--tray";

    /// <summary>
    /// Test-only sentinel a worker-mode launch can carry as its 4th argument: the worker then reports
    /// whether <see cref="AppPaths"/> was touched, through <see cref="AppPathsTouchTracker"/>.
    /// </summary>
    internal const string ReportAppPathsTouchArgument = "--report-apppaths-touch";

    private LoggingService? _logging;
    private SettingsService? _settings;
    private TrayIconService? _tray;
    private AutomationScheduler? _scheduler;
    private AutomationTaskSync? _taskSync;
    private ServiceSetup? _serviceSetup;
    private ServiceConfigWriter? _serviceConfigWriter;
    private ElevatedHost? _elevated;
    private BusySignal? _busySignal;
    private ExitRequestListener? _exitRequests;
    private DispatcherTimer? _busyTimer;
    private System.Windows.Interop.HwndSource? _installerListener;
    private bool _isExiting;
    private bool _isWorker;

    /// <summary>A focus request that arrived before there was a window to show.</summary>
    private bool _focusRequestedEarly;

    internal bool IsExiting => _isExiting;

    /// <summary>The startup impact figures (cache, service and worker routes) for the Startup window.</summary>
    internal Services.Startup.StartupImpactCoordinator? StartupImpact { get; private set; }

    /// <summary>Set once the UI is up, so a real exit can ask before it ends installs or a cleanup run.</summary>
    private MainViewModel? _mainViewModel;

    /// <summary>Known before OnStartup, because the constructor already has to act on it.</summary>
    private static bool RunningAsWorker => ElevationService.IsElevatedWorkerProcess;

    public App()
    {
        // The elevated worker writes nothing to disk: %TEMP% belongs to the unelevated user, who can
        // point it somewhere only administrators may write. It reports through the pipe instead.
        if (RunningAsWorker)
            return;

        // The service runs as SYSTEM: the last-resort note goes to the temp folder, which a user can plant links in.
        if (Services.BackgroundService.ServiceArguments.IsRequested(Environment.GetCommandLineArgs().Skip(1)))
            return;

        // Installed first, before WPF loads its resources and before the real log exists: a crash this early writes one line to a place that always exists.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            WriteLastResortCrashNote(args.ExceptionObject as Exception);

            // The CLR ends the process right after this handler returns, so flush what the background log writer still holds.
            _logging?.Flush();
        };
    }

    private bool _titleBarStyled;

    /// <summary>
    /// Makes the window buttons (minimise / maximise / close) light up under the mouse. WPF-UI drives that
    /// highlight only from a win32 message hook that may never be installed here. Done in code because a XAML
    /// style deriving from the implicit TitleBarButton style is a self-reference that strips the template.
    /// The trigger sets the button's own MouseOverBackground, so the close button stays red.
    /// The same style names the three buttons for screen readers: WPF-UI gives them no name of their own.
    /// </summary>
    internal void StyleTitleBarButtons()
    {
        try
        {
            if (_titleBarStyled)
                return;

            var key = typeof(Wpf.Ui.Controls.TitleBarButton);
            if (Resources[key] is not Style existing)
                return;

            var style = new Style(key, existing);
            var trigger = new System.Windows.Trigger
            {
                Property = System.Windows.Controls.Control.IsMouseOverProperty,
                Value = true,
            };

            trigger.Setters.Add(new Setter(
                System.Windows.Controls.Control.BackgroundProperty,
                new System.Windows.Data.Binding(nameof(Wpf.Ui.Controls.Button.MouseOverBackground))
                {
                    RelativeSource = System.Windows.Data.RelativeSource.Self,
                }));

            style.Triggers.Add(trigger);

            foreach (var (part, nameKey) in new[] { ("PART_MinimizeButton", "TitleBarMinimize"), ("PART_MaximizeButton", "TitleBarMaximize"), ("PART_CloseButton", "TitleBarClose") })
            {
                var named = new System.Windows.Trigger { Property = FrameworkElement.NameProperty, Value = part };
                named.Setters.Add(new Setter(
                    System.Windows.Automation.AutomationProperties.NameProperty,
                    new System.Windows.Data.Binding($"[{nameKey}]") { Source = LocalizationService.Instance, Mode = System.Windows.Data.BindingMode.OneWay }));
                style.Triggers.Add(named);
            }

            style.Seal();
            Resources[key] = style;
            _titleBarStyled = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // A cosmetic hover state is never worth failing startup over.
            _logging?.Warn($"Could not add the title-bar hover state: {ex.Message}");
        }
    }

    /// <summary>
    /// True when autostart launched this copy into the tray. Closing the window then keeps it there
    /// regardless of the close-to-tray setting: the whole point of autostart is the interval scanner,
    /// and it would otherwise stop the first time the user looked at the window and closed it again.
    /// </summary>
    internal bool StartedInTray { get; private set; }

    internal const string SetAutostartArgument = "--set-autostart";
    internal const string ClearAutostartArgument = "--clear-autostart";

    /// <summary>
    /// Handles the installer's autostart request and reports whether this process was started only for
    /// that. Returns false for an ordinary start, which then continues as usual.
    /// </summary>
    private bool ApplyAutostartRequest(string[] args, LoggingService logging)
    {
        var enable = args.Contains(SetAutostartArgument, StringComparer.OrdinalIgnoreCase);
        var disable = args.Contains(ClearAutostartArgument, StringComparer.OrdinalIgnoreCase);

        if (!enable && !disable)
            return false;

        var applied = new AutostartService(logging).TrySet(enable);
        logging.Info($"Autostart {(enable ? "enabled" : "removed")} on request from Setup: {(applied ? "done" : "refused by the registry")}.");

        if (applied)
        {
            // The settings window reads the stored preference, not the registry, so leaving it behind
            // would show the switch off while the app really does start with Windows.
            // Save() throws once its retries run out (a scanner holding the file); the registry change
            // already happened, so that must not turn into a fatal dialog and a failed exit for Setup.
            var settings = new SettingsService(logging);
            settings.Current.Autostart = enable;
            try
            {
                settings.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logging.Warn($"Autostart applied, but settings.json could not be updated: {ex.Message}");
            }
        }

        Shutdown(applied ? 0 : 1);
        return true;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // WpfHarness builds a real Application but never calls Run(); WPF still fires OnStartup, so real startup is skipped for tests.
        if (SuppressRealStartupForTests)
            return;

        Views.Behaviors.KeyboardFocusCue.Register();

#if DEBUG
        // Review harness: opens every window and state with fake data and shoots it. Debug builds only.
        if (Review.ReviewMode.IsRequested(e.Args))
        {
            StyleTitleBarButtons();
            await Review.ReviewMode.RunAsync(this, e.Args);
            return;
        }
#endif

        // The Windows service decides first of all: as SYSTEM it must not reach the log, the crash handlers or AppPaths.
        if (await TryRunAsServiceAsync(e.Args))
            return;

        // Decided before anything else: the worker must stay headless even when it crashes, otherwise
        // a dialog nobody can see would block its shutdown, and it must not open a log file, because
        // every directory it could log into belongs to the unelevated user.
        _isWorker = ElevationService.IsWorkerInvocation(e.Args);

        var logging = _isWorker ? new LoggingService(ElevatedWorker.CollectLog) : new LoggingService();
        _logging = logging;
        ProcessRunner.Diagnostics = logging.Warn;

        if (NativeLibraryHardening.DefaultDirectoriesError != 0)
            logging.Warn($"Could not restrict the native library search path (error {NativeLibraryHardening.DefaultDirectoriesError}).");

        // Wired once so every drive's WMI read reaches the real log.
        Services.Cleanup.DriveMediaTypeReader.Log = logging.Info;
        PowerActionPrompt.Log = logging.Info;
        HelpWindow.Logging = logging;

        InstallCrashHandlers(logging);

        if (!_isWorker)
            StyleTitleBarButtons();

        try
        {
            // Elevated worker mode: no UI, no single-instance guard (it is a child of the running app).
            if (_isWorker)
            {
                try
                {
                    // Fail closed: without the id of the process that serves the pipe there is no way to
                    // tell the app apart from anyone else who may be serving that name by then.
                    if (e.Args.Length < 3 || !int.TryParse(e.Args[2], out var serverProcessId))
                    {
                        logging.Error("Worker started without a pipe name and a server process id.");
                        Shutdown(6);
                        return;
                    }

                    // Started by the background service: limited to what the account's protected config allows, and
                    // without that config it does nothing at all.
                    if (e.Args.Length > 3 && e.Args[3] == ServiceControlProtocol.ViaServiceArgument
                        && !ViaServiceWorkerScope.TryApply(logging))
                    {
                        Shutdown(7);
                        return;
                    }

                    logging.Info("Starting elevated worker.");
                    // The touch report is a test probe that never has a server to reach: a short connect
                    // timeout keeps that test from waiting out the full production timeout.
                    var connectTimeoutMs = e.Args.Contains(ReportAppPathsTouchArgument) ? 1_000 : 30_000;
                    Shutdown(await ElevatedWorker.RunAsync(e.Args[1], serverProcessId, logging, connectTimeoutMs));
                }
                finally
                {
                    if (e.Args.Contains(ReportAppPathsTouchArgument))
                        Console.WriteLine($"AppPathsTouched={AppPathsTouchTracker.WasTouched}");
                }

                return;
            }

            // The command line (--list, --install, --cleanup, --help) answers in the console and never opens a window.
            if (await TryRunCommandLineAsync(e.Args, logging))
                return;

            // A hidden scheduled run names its job; a refused id ends here, before any window or lock.
            if (!TryReadBackgroundLaunch(e.Args, logging))
            {
                Shutdown(BackgroundLaunch.BadArgumentExitCode);
                return;
            }

            // Setup asks for the autostart entry instead of writing it: it may run as a different administrator whose HKCU is not the user's. Started with runasoriginaluser, this lands in the right hive.
            if (ApplyAutostartRequest(e.Args, logging))
                return;

            // As early as possible in the normal process, before any user action could start an elevated
            // job; see ElevationService.LockSelfImage.
            ElevationService.LockSelfImage(logging);

            // A portable self-update starts this copy while the old one is still shutting down: waiting for it
            // first is what keeps the single-instance lock and the old image free by the time they are needed.
            if (!Services.SelfUpdate.AfterUpdateHandoff.AcquireAfterWaiting(
                    e.Args,
                    Services.SelfUpdate.AfterUpdateHandoff.WaitForProcessExit,
                    Services.SelfUpdate.SelfUpdateService.CleanupPreviousUpdate,
                    () => SingleInstanceService.TryAcquire(logging)))
            {
                // The running app's own scheduler covers the job within a minute: nothing to send and nothing to log.
                if (_backgroundLaunch is not null)
                {
                    Shutdown();
                    return;
                }

                // Hand over to the running instance. If it cannot be reached, say so: an exit with no window reads as a failure to start.
                if (await SingleInstanceService.NotifyExistingInstanceAsync())
                {
                    logging.Info("Another instance is already running; asked it to show itself.");
                }
                else
                {
                    logging.Warn("Another instance holds the lock but did not respond to the focus request.");
                    // A command line run holds the lock without a window: say that instead of "already running".
                    var busyKey = Services.Cli.CliRunMarker.IsActive() ? "CliRunActiveDialog" : "AlreadyRunning";
                    Dialogs.Info(LocalizationService.Instance[busyKey]);
                }

                Shutdown();
                return;
            }

            logging.Info("Application starting.");

            // Started before the UI is built so a second launch in that window is handed over instead of reported as "already running".
            SingleInstanceService.StartListening(RequestFocus, logging);

            StartUi(e, logging);
            logging.Info("Startup complete.");
        }
        catch (Exception ex)
        {
            logging.Error("Startup failed", ex);
            ReportFatal(ex, logging);
            Shutdown(1);
        }
    }

    private void StartUi(StartupEventArgs e, LoggingService logging)
    {
        var settings = _settings = new SettingsService(logging);
        StartedInBackground = _backgroundLaunch is not null;

        // Retention sweeps for logs and history: housekeeping, fire-and-forget and off the UI thread so first paint is not delayed.
        _ = Background.Run(
            Task.Run(() => logging.CleanupOldLogs(settings.Current.Logs.RetentionDays)), logging, "log retention sweep");

        // Runs on every start until a slider is moved by hand; recomputing the same numbers is harmless.
        if (!settings.Current.ParallelismChosenByUser)
            TuneParallelismForThisMachine(settings, logging);

        logging.Event(
            ActivityLog.App,
            $"start {Services.SelfUpdate.SelfUpdateService.CurrentVersion} "
            + $"{(AppPaths.IsInstalled ? "installed" : "portable")}{(e.Args.Contains(TrayArgument) ? " tray" : string.Empty)}{(StartedInBackground ? " background" : string.Empty)}");

        // The sources are built by SourceRegistry, which has no settings, so the download virus scan
        // reads a static gate. Set it before anything can download.
        Services.Security.MalwareScanner.ScanDownloads = settings.Current.Security.ScanDownloads;

        var themeService = new ThemeService();
        themeService.SetUseSystemAccent(settings.Current.Ui.UseSystemAccent);
        var iconCache = new IconCacheService(logging);
        var history = new HistoryService(logging);
        ProblemReport.Configure(settings, history, logging);
        DiagnosticsBundle.Configure(settings, logging);

        // Fire-and-forget off the UI thread; HistoryService's own lock serialises it against a concurrent Append.
        _ = Background.Run(
            Task.Run(() => history.CleanupOldEntries(settings.Current.HistoryRetentionDays)), logging, "history retention sweep");
        _ = Background.Run(Task.Run(() => AppDataCleaner.DeleteStaleTempSiblings(AppPaths.DataDirectory, TimeSpan.FromDays(1))), logging, "stale temp sweep");

        // Removed leftovers stay restorable for 14 days; the user's quarantine folders past that go now (the
        // machine ones go with the next elevated removal, which needs no extra prompt).
        _ = Background.Run(
            Task.Run(() => Services.Uninstall.QuarantineStore.Prune(
                Services.Uninstall.QuarantineStore.UserRoot(), DateTime.Now, logging)),
            logging, "leftover quarantine sweep");

        // An installed update leaves its downloaded setup in the temp folder (it runs from there after this
        // process is gone); a day later nothing can still be using it.
        _ = Background.Run(
            Task.Run(() => Services.SelfUpdate.SelfUpdateService.SweepStaleDownloads(
                Path.GetTempPath(), TimeSpan.FromDays(1), logging)),
            logging, "stale update download sweep");

        // --mock-sources: fake providers for offline UI and VM testing. isMockSession rides the same switch so InstallQueue never elevates for a mock row (the elevated worker builds the real provider set).
        var isMockSession = e.Args.Contains("--mock-sources");
#if DEBUG
        // --crash-test: a Debug build only; raises an unhandled exception a moment after start so the crash dump and the crash window can be driven end to end.
        if (e.Args.Contains("--crash-test"))
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() => throw new InvalidOperationException("Forced crash for testing.")));
#endif
        var sources = isMockSession
            ? MockUpdateSource.CreateAll(showcase: e.Args.Contains("--showcase"))
            : SourceRegistry.CreateAll(logging);
        var scanOrchestrator = new ScanOrchestrator(
            sources, logging, id => settings.Current.Sources.GetValueOrDefault(id, true),
            maxParallelSources: () => settings.Current.Scan.MaxParallelSources);
        // One administrator prompt for the whole session: the first admin job starts the helper, everything
        // after it (installs, removals, cleanup) goes to that same process.
        _elevated = new ElevatedHost(logging);
        // A session that is up for something else reads the startup measurement along, once per boot and without a prompt.
        var startupImpact = new Services.Startup.StartupImpactCoordinator(
            new Services.Startup.StartupImpactStore(Services.Startup.StartupImpactStore.DefaultPath, logging), logging,
            () => DateTimeOffset.UtcNow, () => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64));
        StartupImpact = startupImpact;
        if (!isMockSession)
        {
            var impactHost = new Services.Startup.ElevatedStartupImpactHost(_elevated);
            _elevated.BecameIdle += () => _ = Background.Run(
                startupImpact.PiggybackAsync(impactHost, CancellationToken.None), logging, "startup impact read");
        }
        var installQueue = new InstallQueue(sources, settings, history, logging, _elevated, isMockSession);

        // Removes the .old image a previous portable self-update left behind, for a start that did not come
        // through the update hand-over (which cleans it up itself, before the single-instance lock).
        Services.SelfUpdate.SelfUpdateService.CleanupPreviousUpdate();

        var autostart = new AutostartService(logging);
        var notifications = new NotificationService(settings, logging);

        Services.SelfUpdate.IUpdateChannel updateChannel =
            new Services.SelfUpdate.PublicUpdateChannel(logging);
        // No client-side timeout: HttpClient's 100 second default also covers reading the body and the artifacts are over 100 MB. The download enforces its own size cap and honours the cancellation token.
        var updateTrafficHandler = new Services.Security.TrafficLoggingHandler { Logging = logging };
        var updateHttpClient = new System.Net.Http.HttpClient(updateTrafficHandler) { Timeout = Timeout.InfiniteTimeSpan };
        var selfUpdate = new Services.SelfUpdate.SelfUpdateService(updateHttpClient, logging, updateChannel);
        var wingetBootstrap = new WingetBootstrapService(updateHttpClient, logging);

        var mainViewModel = new MainViewModel(
            settings, logging, themeService, scanOrchestrator, iconCache, installQueue, history, autostart,
            notifications, selfUpdate, sources, _elevated, wingetBootstrap: wingetBootstrap);
        _mainViewModel = mainViewModel;
        mainViewModel.CleanupPrescanAllowed = !IsUnattended && !StartedInBackground;
        mainViewModel.UninstallPrefetchAllowed = !IsUnattended && !StartedInBackground;
        var mainWindow = new MainWindow(mainViewModel, themeService, settings, logging);

        MainWindow = mainWindow;
        ArrangeWhatsNew(mainWindow, mainViewModel, settings);

        _tray = new TrayIconService(logging);
        _tray.OpenRequested += () => Dispatcher.Invoke(mainWindow.BringToFront);
        _tray.BalloonClicked += () => Dispatcher.Invoke(mainViewModel.SelectRowsOfLastBalloon);
        mainViewModel.OpenAppRequested += () => Dispatcher.Invoke(mainWindow.BringToFront);
        _tray.ScanRequested += () => Dispatcher.Invoke(() => mainViewModel.ScanCommand.Execute(null));
        // The same actions as the toolbar buttons and their shortcuts. Cleanup and uninstaller are independent windows;
        // history and settings are owned dialogs, so the main window comes up first to be their owner.
        _tray.CleanupRequested += () => Dispatcher.Invoke(() => mainViewModel.ShowCleanupCommand.Execute(null));
        _tray.UninstallerRequested += () => Dispatcher.Invoke(() => mainViewModel.ShowUninstallerCommand.Execute(null));
        _tray.HistoryRequested += () => Dispatcher.Invoke(() =>
        {
            mainWindow.BringToFront();
            mainViewModel.ShowHistoryCommand.Execute(null);
        });
        _tray.SettingsRequested += () => Dispatcher.Invoke(() =>
        {
            mainWindow.BringToFront();
            mainViewModel.ShowSettingsCommand.Execute(null);
        });
        _tray.HelpRequested += () => Dispatcher.Invoke(() => HelpWindow.ShowFor(HelpTopic.Main));
        _tray.ExitRequested += () => Dispatcher.Invoke(ExitApplication);
        _tray.SetStatus(mainViewModel.CurrentTrayStatus());
        mainViewModel.TrayStatusChanged += status => Dispatcher.Invoke(() => _tray.SetStatus(status));
        _tray.Show();

        notifications.NotificationRequested += (title, message) => _tray.ShowBalloon(title, message);
        mainViewModel.LanguageChanged += () => _tray.RefreshLocalization();

        // --tray: started by autostart, so come up in the background without stealing focus
        StartedInTray = e.Args.Contains(TrayArgument);

        // What is due is decided by the stored last runs, so a restart never resets a schedule. A start in the tray
        // lets the machine settle first: the first check waits for the startup delay.
        _scheduler = new AutomationScheduler(
            settings, logging, new AutomationStateStore(logging),
            () => AutomationJobs(settings, mainViewModel, logging),
            notifications, isOnline: NetworkAvailability.IsOnline);
        if (StartedInBackground)
            StartBackgroundRun(mainWindow, mainViewModel, notifications, settings, logging);
        else
            _scheduler.Start(StartedInTray ? TimeSpan.FromMinutes(settings.Current.Automation.StartupDelayMinutes) : null);

        StartBackgroundTaskSync(settings, logging, mainViewModel);

        StartStartupGuard(settings, logging);

        StartInstallerSignals(mainWindow, mainViewModel);

        // So the installer can put this copy back after replacing it: started from
        // the tray, it comes back to the tray rather than throwing a window at the user.
        if (!StartedInBackground)
            RestartRegistration.Register(StartedInTray ? TrayArgument : null, logging);

        if (!StartedInTray && !StartedInBackground)
        {
            // Process start to the first painted frame; ContentRendered can fire again, so the handler detaches after the first hit.
            var processStart = System.Diagnostics.Process.GetCurrentProcess().StartTime;
            EventHandler? onFirstPaint = null;
            onFirstPaint = (_, _) =>
            {
                mainWindow.ContentRendered -= onFirstPaint;
                logging.Event(ActivityLog.App, ActivityLog.FirstPaint(processStart, DateTime.Now));
            };
            mainWindow.ContentRendered += onFirstPaint;

            mainWindow.Show();
        }

        // a handover that arrived while the window was still being built
        if (_focusRequestedEarly)
        {
            _focusRequestedEarly = false;
            mainWindow.BringToFront();
        }

        // An autostart (tray) launch has nobody looking at the window, so its scan goes the scheduled way and announces what it found.
        if (settings.Current.Scan.OnStart && !StartedInBackground)
        {
            _ = StartedInTray
                ? Background.Run(_scheduler.RunAtStartAsync("scan"), logging, "tray start scan")
                : mainViewModel.ScanCommand.ExecuteAsync(null);
        }

        // A local disk read only, so this runs synchronously and unconditionally, including
        // unattended launches, unlike the network check right below.
        mainViewModel.RefreshCleanupHint();

        // On a background thread so the release lookup and its first synchronous steps never hold up the
        // dispatcher during startup. WPF marshals the resulting property changes itself.
        if (!StartedInBackground)
            _ = Task.Run(() => mainViewModel.CheckForSelfUpdateAsync(CancellationToken.None));
    }

    /// <summary>
    /// The jobs the scheduler runs. Read at every tick, so a changed setting applies without a restart: the update scan
    /// always, the automatic update run only while the user has switched it on, one cleanup job per enabled plan and one per enabled own-task timer.
    /// </summary>
    private static List<IAutomationJob> AutomationJobs(SettingsService settings, MainViewModel mainViewModel, LoggingService logging)
    {
        var automation = settings.Current.Automation;
        var jobs = new List<IAutomationJob>
        {
            new DelegateAutomationJob("scan", automation.ScanSchedule, _ => mainViewModel.RunScheduledScanAsync()),
        };

        if (automation.Update.Enabled)
            jobs.Add(new DelegateAutomationJob("update", automation.Update.Schedule, mainViewModel.RunAutoUpdateAsync));

        jobs.AddRange(mainViewModel.CleanupPlanJobs());
        jobs.AddRange(mainViewModel.CustomTaskTimerJobs());

        if (StartupGuardJob(settings, logging) is { } guardJob)
            jobs.Add(guardJob);

        return jobs;
    }

    /// <summary>
    /// Keeps the Task Scheduler tasks equal to the settings: at every start (which also follows a moved portable
    /// folder), on every settings change (debounced) and on a reset. Never in an unattended run.
    /// </summary>
    private void StartBackgroundTaskSync(SettingsService settings, LoggingService logging, MainViewModel mainViewModel)
    {
        // A task-started copy would rewrite the very task that started it.
        if (IsUnattended || StartedInBackground)
            return;

        var sync = _taskSync = new AutomationTaskSync(
            new TaskSchedulerClient(logging), () => settings.Current.Automation, () => settings.Current.StartupManager,
            () => ServiceAvailability.Current(settings.Current.Automation).Route == BackgroundRoute.Service, logging,
            customTaskExists: new Services.Cleanup.CustomTasks.CustomCleanupTaskStore(settings, logging).Exists);
        settings.SaveRequested += sync.RequestSync;

        // The service is set up (after a question) once a plan needs it, and the task sync follows its outcome.
        // The protected config the service acts on follows the settings once the user is done editing, never at start.
        var configWriter = _serviceConfigWriter = new ServiceConfigWriter(
            settings, _elevated, logging, () => ServiceAvailability.Current(settings.Current.Automation).Route == BackgroundRoute.Service);
        settings.EditingFinished += () => _ = Background.Run(configWriter.PushIfChangedAsync(), logging, "service config push");

        // An edit in the open settings window reaches the service once the edits pause, not only when the window closes.
        settings.SaveRequested += () => _ = Background.Run(configWriter.PushAfterEditAsync(), logging, "service config push after edit");

        var serviceSetup = _serviceSetup = new ServiceSetup(settings, _elevated, logging, () =>
        {
            sync.RequestSync();
            _ = Background.Run(configWriter.PushIfChangedAsync(), logging, "service config push");
        });
        settings.SaveRequested += () => _ = Background.Run(serviceSetup.EvaluateAsync(), logging, "background service setup");
        settings.WasReset += () => _ = Background.Run(sync.RemoveAllAsync(), logging, "background task removal");
        _ = Background.Run(sync.SyncAsync(), logging, "background task sync");

        var state = new AutomationStateStore(logging);
        mainViewModel.AutomationLinks = new SettingsAutomationLinks
        {
            SyncNow = sync.SyncAsync,
            LastError = () => sync.LastError,
            ConfigPending = () => configWriter.Pending,
            PushConfig = configWriter.PushIfChangedAsync,
            ServiceOffered = () => ServiceAvailability.IsPerMachineInstall(AppPaths.IsInstalled, Environment.ProcessPath, ProgramFilesPaths.ProgramFiles),
            ServiceRouteActive = () => ServiceAvailability.Current(settings.Current.Automation).Route == BackgroundRoute.Service,
            RemoveService = serviceSetup.RemoveAsync,
            SubscribeStatus = callback =>
            {
                sync.LastErrorChanged += callback;
                configWriter.PendingChanged += callback;
                return new StatusSubscription(() =>
                {
                    sync.LastErrorChanged -= callback;
                    configWriter.PendingChanged -= callback;
                });
            },
            LastRun = id => state.GetLastRun(id),
            GuardCount = key => state.GetGuardEnforcements(key),
        };
    }

    /// <summary>Ends a subscription to the sync's and the config writer's events when disposed.</summary>
    private sealed class StatusSubscription(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }

    /// <summary>
    /// True when nobody is there to click anything: a build, a test run or a scripted launch (`--unattended`,
    /// or WU_UNATTENDED set by build.bat), or when headless dialog suppression is on. Computed live so callers
    /// long after startup can ask too.
    /// </summary>
    public static bool IsUnattended =>
        !ForceAttendedForTest &&
        (Environment.GetCommandLineArgs().Contains("--unattended", StringComparer.OrdinalIgnoreCase)
        || Environment.GetEnvironmentVariable("WU_UNATTENDED") is { Length: > 0 }
        || Dialogs.SuppressInteractiveDialogs);

    /// <summary>
    /// Test-only: <c>WpfHarness</c> makes <see cref="IsUnattended"/> true for the whole test run; this lets one
    /// test exercise a path such as the interactive-retry gate without weakening the gate itself.
    /// </summary>
    internal static bool ForceAttendedForTest { get; set; }

    /// <summary>
    /// Test-only, set by <c>WpfHarness</c> before its Application is constructed: skips the real startup
    /// pipeline (sources, scan, MainViewModel) that OnStartup would otherwise run on the harness Dispatcher.
    /// </summary>
    internal static bool SuppressRealStartupForTests { get; set; }

    /// <summary>Raises the window, or remembers to once there is one.</summary>
    private void RequestFocus() => Dispatcher.Invoke(() =>
    {
        if (MainWindow is MainWindow window)
            window.BringToFront();
        else
            _focusRequestedEarly = true;
    });

    /// <summary>Two things the installer relies on: it can see whether work is running (a mutex that exists
    /// exactly then), and it can ask the app to close even when the app only hides on "close". The close
    /// request is listened for on the main window and on a hidden window of its own, because an autostart
    /// into the tray never gives the main window a handle.</summary>
    private void StartInstallerSignals(MainWindow mainWindow, MainViewModel mainViewModel)
    {
        _busySignal = new BusySignal(logging: _logging);
        _busyTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _busyTimer.Tick += (_, _) => _busySignal.Set(mainViewModel.WorkIsRunning);
        _busyTimer.Start();

        // The timer alone can show the signal half a second late, so the two flags every install and cleanup run raises first are followed at once.
        mainViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.IsInstalling) or nameof(MainViewModel.IsCleanupRunning)
                or nameof(MainViewModel.IsUninstallRunning))
                _busySignal?.Set(mainViewModel.WorkIsRunning);
        };

        // An elevated copy cannot be closed by the unelevated Setup, so it is asked through an event instead. The
        // request arrives on a pool thread and is judged on the UI thread, where the running state is read.
        _exitRequests = ExitRequestListener.Start(
            () => _ = Dispatcher.InvokeAsync(() => HandleInstallerExitRequest(mainViewModel)), _logging);

        Func<bool> isBusy = () => mainViewModel.WorkIsRunning;
        _installerListener = InstallerCloseRequest.CreateListener(Dispatcher, ExitWithoutPrompt, isBusy, LogRefusedCloseRequest);
        mainWindow.SourceInitialized += (_, _) =>
        {
            if (System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle) is { } source)
                InstallerCloseRequest.Attach(source, Dispatcher, ExitWithoutPrompt, isBusy, LogRefusedCloseRequest);
        };
    }
}
