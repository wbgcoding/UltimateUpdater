using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater;

// The hidden scheduled run (--background <job>): no window, one job, then out.
public partial class App : Application
{
    private BackgroundLaunch? _backgroundLaunch;
    private DispatcherTimer? _lingerTimer;
    private bool _inBackgroundMode;
    private bool _backgroundBalloonShown;
    private long _backgroundActivityTicks;

    /// <summary>
    /// True for a copy started by the Task Scheduler or the service for one scheduled job. It behaves like a tray
    /// start (no window), plus: low priority until the user opens the window, no restart registration, no start
    /// scans or self-update check, and an exit once the job and the last balloon are done.
    /// </summary>
    internal bool StartedInBackground { get; private set; }

    /// <summary>
    /// Reads <c>--background &lt;job&gt;</c>. False means the id was refused and the process must end with
    /// <see cref="BackgroundLaunch.BadArgumentExitCode"/> before any window exists.
    /// </summary>
    private bool TryReadBackgroundLaunch(string[] args, LoggingService logging)
    {
        if (!BackgroundLaunch.IsRequested(args))
            return true;

        if (BackgroundLaunch.TryParse(args, out _backgroundLaunch))
            return true;

        // The refused text is never logged: it is whatever the caller put on the command line.
        logging.Warn("A background start was refused: it needs exactly one known job id.");
        return false;
    }

    /// <summary>Runs the named job once and ends the process after the linger time, unless the app stays as a tray app.</summary>
    private void StartBackgroundRun(
        MainWindow window, MainViewModel viewModel, NotificationService notifications, SettingsService settings,
        LoggingService logging)
    {
        var launch = _backgroundLaunch!;
        _inBackgroundMode = true;
        ProcessPowerThrottling.EnterProcessBackgroundMode();
        _tray?.UseBackgroundRunTooltip();

        // The user opening the window ends the low priority, so the window is never sluggish.
        window.IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is true)
                LeaveBackgroundMode();
        };

        notifications.NotificationRequested += (_, _) =>
        {
            _backgroundBalloonShown = true;
            TouchBackgroundActivity();
        };

        // A tray app (close to tray on) keeps its normal scheduler, which also runs this job when it is due.
        if (settings.Current.Ui.CloseToTray)
        {
            _scheduler?.Start(TimeSpan.FromMinutes(settings.Current.Automation.StartupDelayMinutes));
            logging.Info($"Background run '{launch.JobId}': the app stays in the tray, its scheduler takes the job.");
            return;
        }

        // An automatic job needing administrator rights asks the service for its elevated worker, never the consent prompt.
        if (_elevated is not null && ServiceAvailability.Current(settings.Current.Automation).Route == BackgroundRoute.Service)
            _elevated.ServiceRoute = ServiceControlClient.RouteFor(launch.JobId, logging);

        _ = Background.Run(RunBackgroundJobAsync(launch, viewModel, settings, logging), logging, "background run");
    }

    private async Task RunBackgroundJobAsync(
        BackgroundLaunch launch, MainViewModel viewModel, SettingsService settings, LoggingService logging)
    {
        try
        {
            if (_scheduler is { } scheduler)
            {
                var ran = await scheduler.RunDueJobAsync(launch.JobId, BackgroundLaunch.MaxConditionWait);
                logging.Info($"Background run '{launch.JobId}' ended ({(ran ? "ran" : "did not run")}).");
            }
        }
        finally
        {
            TouchBackgroundActivity();

            // The icon was there for the work; one that has a balloon behind it stays so a click still finds it.
            if (!_backgroundBalloonShown && !IsExiting)
                _tray?.Hide();

            StartLingerTimer(viewModel, settings, logging);
        }
    }

    private void StartLingerTimer(MainViewModel viewModel, SettingsService settings, LoggingService logging)
    {
        var linger = BackgroundLaunch.Linger();
        var timer = _lingerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(linger.TotalSeconds / 4, 1, 5)) };
        timer.Tick += (_, _) =>
        {
            if (_isExiting)
                return;

            // Never leave while something is going on or on screen; the clock starts again when it ends.
            var occupied = viewModel.WorkIsRunning
                || DefragRunState.IsRunning
                || settings.Current.Ui.CloseToTray
                || Windows.OfType<Window>().Any(window => window.IsVisible);
            if (occupied)
            {
                TouchBackgroundActivity();
                return;
            }

            // Read per tick: a balloon that arrives after the job extends the wait from that moment on.
            var idle = DateTime.UtcNow - new DateTime(Interlocked.Read(ref _backgroundActivityTicks), DateTimeKind.Utc);
            if (idle < BackgroundLaunch.LingerAfterJob(linger, _backgroundBalloonShown))
                return;

            timer.Stop();
            logging.Info("Background run: nothing left to show, exiting.");
            ExitApplication();
        };
        timer.Start();
    }

    private void TouchBackgroundActivity() => Interlocked.Exchange(ref _backgroundActivityTicks, DateTime.UtcNow.Ticks);

    private void LeaveBackgroundMode()
    {
        if (!_inBackgroundMode)
            return;

        _inBackgroundMode = false;

        // The user is here now: any later administrator request is theirs to confirm.
        if (_elevated is not null)
            _elevated.ServiceRoute = null;

        ProcessPowerThrottling.ExitProcessBackgroundMode();
        _tray?.UseNormalTooltip();
    }
}
