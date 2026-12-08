using System.Windows.Threading;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.Automation;

/// <summary>One thing the scheduler starts by itself: the update scan, the automatic update run, a cleanup plan, a task.</summary>
public interface IAutomationJob
{
    /// <summary>Stable id the last run is stored under ("scan", "update", "cleanup-&lt;id&gt;", "task-&lt;id&gt;").</summary>
    string Id { get; }

    AutomationSchedule Schedule { get; }

    /// <summary>Does the work. Returns whether it ran; false means it stepped aside (an install or another scan is
    /// busy) and stays due, so the next tick tries again instead of a whole schedule step later.</summary>
    Task<bool> RunAsync(CancellationToken cancellationToken);
}

/// <summary>A job made of a delegate.</summary>
public sealed class DelegateAutomationJob(
    string id, AutomationSchedule schedule, Func<CancellationToken, Task<bool>> run) : IAutomationJob
{
    public string Id { get; } = id;

    public AutomationSchedule Schedule { get; } = schedule;

    public Task<bool> RunAsync(CancellationToken cancellationToken) => run(cancellationToken);
}

/// <summary>
/// In-process timer for every automatic run. Once a minute it asks each job whether it is due (the schedule
/// against the last run kept in <see cref="AutomationStateStore"/>, so a restart never resets it) and starts the due
/// ones one after the other, unless the machine is on battery, on a metered or missing connection or the user is
/// busy: such a job stays due and runs as soon as the condition is gone. A scheduled run only notifies unless the
/// user switched on automatic installs or a cleanup plan (Settings, Automation), which are off by default.
/// </summary>
public sealed class AutomationScheduler : IDisposable
{
    private const string SteppedAside = "an install or another scan is running";

    private static readonly TimeSpan DefaultFirstTick = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _firstTick;
    private readonly SettingsService _settings;
    private readonly LoggingService _logging;
    private readonly AutomationStateStore _state;
    private readonly Func<IReadOnlyList<IAutomationJob>> _jobs;
    private readonly NotificationService? _notifications;
    private readonly Func<bool> _isMetered;
    private readonly Func<bool> _isOnline;
    private readonly Func<bool> _isOnAc;
    private readonly Func<bool> _isUserBusy;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<DateTimeOffset?> _logonTime;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly CancellationTokenSource _stop = new();

    // Why a job was last skipped, so a reason that holds for hours is logged once, not once a minute.
    private readonly Dictionary<string, string> _skipReasons = [];
    private bool _isRunning;

    /// <param name="jobs">Asked on every tick, so a changed setting applies without a restart.</param>
    /// <param name="notifications">Gets <see cref="NotificationService.FlushHeld()"/> on every tick.</param>
    /// <param name="isMetered">Test seam (default <see cref="MeteredConnection.IsMetered"/>): the real probe reads
    /// whatever connection genuinely happens to be active on the host it runs on.</param>
    /// <param name="isOnline">The internet probe the app passes (<see cref="NetworkAvailability.IsOnline"/>); left
    /// out (tests), every tick counts as online.</param>
    /// <param name="isOnAc">Default <see cref="PowerStatus.IsOnAcPower"/>.</param>
    /// <param name="isUserBusy">Default <see cref="QuietMode.IsUserBusy"/>.</param>
    /// <param name="now">Clock; default the system clock.</param>
    /// <param name="logonTime">When the user signed in; default <see cref="SessionInfo.LogonTime"/>.</param>
    /// <param name="delay">Waits for the startup delay; default <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    public AutomationScheduler(
        SettingsService settings, LoggingService logging, AutomationStateStore state,
        Func<IReadOnlyList<IAutomationJob>> jobs, NotificationService? notifications = null,
        Func<bool>? isMetered = null, Func<bool>? isOnline = null, Func<bool>? isOnAc = null,
        Func<bool>? isUserBusy = null, Func<DateTimeOffset>? now = null, Func<DateTimeOffset?>? logonTime = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _settings = settings;
        _logging = logging;
        _state = state;
        _jobs = jobs;
        _notifications = notifications;
        _isMetered = isMetered ?? MeteredConnection.IsMetered;
        _isOnline = isOnline ?? (() => true);
        _isOnAc = isOnAc ?? PowerStatus.IsOnAcPower;
        _isUserBusy = isUserBusy ?? QuietMode.IsUserBusy;
        _now = now ?? (() => DateTimeOffset.Now);
        _logonTime = logonTime ?? (() => SessionInfo.LogonTime());
        _delay = delay ?? ((span, token) => Task.Delay(span, token));

        // Once a minute; the schedules themselves are compared against the stored last run.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += async (_, _) => await TickAsync();

        _firstTick = new DispatcherTimer();
        _firstTick.Tick += async (_, _) =>
        {
            _firstTick.Stop();
            await TickAsync();
        };
    }

    /// <summary>Starts the minute timer and one early check; nothing is assumed about the last run, the state decides.</summary>
    /// <param name="firstTickDelay">When the early check happens (default five seconds); a start in the tray passes
    /// its startup delay so the first run waits for the machine to settle.</param>
    public void Start(TimeSpan? firstTickDelay = null)
    {
        _firstTick.Interval = firstTickDelay is { } given && given > DefaultFirstTick ? given : DefaultFirstTick;
        _firstTick.Start();
        _timer.Start();
    }

    /// <summary>
    /// The start in the tray: waits the startup delay (<c>Automation.StartupDelayMinutes</c>, 0 = now), then runs
    /// the job when its schedule says it is due. A job without a schedule runs anyway: starting with the app was
    /// the user's own choice. A job that ran within its schedule stays quiet.
    /// </summary>
    public async Task RunAtStartAsync(string jobId)
    {
        var minutes = _settings.Current.Automation.StartupDelayMinutes;
        if (minutes > 0)
        {
            try
            {
                await _delay(TimeSpan.FromMinutes(minutes), _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        var job = SafeJobs().FirstOrDefault(candidate => candidate.Id == jobId);
        if (job is null)
            return;

        if (job.Schedule.Kind != ScheduleKind.Off)
        {
            await TickAsync();
            return;
        }

        if (_isRunning)
            return;

        _isRunning = true;
        try
        {
            await RunJobAsync(job);
        }
        finally
        {
            _isRunning = false;
        }
    }

    /// <summary>Internal, not private, so a test can call it directly instead of waiting on the real
    /// one-minute <see cref="DispatcherTimer"/> tick.</summary>
    internal async Task TickAsync()
    {
        FlushHeldMessages();

        if (_isRunning)
            return;

        _isRunning = true;
        try
        {
            var now = _now();
            var logon = _logonTime();
            var due = new List<(IAutomationJob Job, DateTimeOffset At)>();
            foreach (var job in SafeJobs())
            {
                if (AutomationScheduleCalculator.NextDue(job.Schedule, _state.GetLastRun(job.Id), now, logon) is { } at && at <= now)
                    due.Add((job, at));
                else
                    _skipReasons.Remove(job.Id);
            }

            if (due.Count == 0)
                return;

            var blocked = await BlockingReasonAsync();
            foreach (var (job, _) in due.OrderBy(item => item.At))
            {
                if (blocked is not null)
                {
                    LogSkip(job.Id, blocked);
                    continue;
                }

                await RunJobAsync(job);
            }
        }
        finally
        {
            _isRunning = false;
        }
    }

    /// <summary>
    /// The hidden start (<c>--background &lt;job&gt;</c>): runs the named job once, if its schedule says it is due. A
    /// sign-in job first waits the startup delay. While a condition holds (battery, metered or missing connection, a busy
    /// user, another run) it looks again every minute for at most <paramref name="maxWait"/>, then gives up and leaves
    /// the job due. Returns whether the job ran.
    /// </summary>
    public async Task<bool> RunDueJobAsync(string jobId, TimeSpan maxWait)
    {
        try
        {
            var delay = _settings.Current.Automation.StartupDelayMinutes;
            if (SafeJobs().FirstOrDefault(candidate => candidate.Id == jobId)?.Schedule.Kind == ScheduleKind.AtLogon && delay > 0)
                await _delay(TimeSpan.FromMinutes(delay), _stop.Token);

            var giveUp = _now() + maxWait;
            while (true)
            {
                // Read again every round: the schedule or the last run may have changed while it waited.
                var job = SafeJobs().FirstOrDefault(candidate => candidate.Id == jobId);
                if (job is null)
                {
                    _logging.Info($"Background run: no job '{jobId}' is configured.");
                    return false;
                }

                if (!AutomationScheduleCalculator.IsDue(job.Schedule, _state.GetLastRun(jobId), _now(), _logonTime()))
                {
                    _logging.Info($"Background run: job '{jobId}' is not due.");
                    return false;
                }

                if (!_isRunning)
                {
                    _isRunning = true;
                    try
                    {
                        var blocked = await BlockingReasonAsync();
                        if (blocked is not null)
                            LogSkip(jobId, blocked);
                        else if (await RunJobAsync(job))
                            return true;
                    }
                    finally
                    {
                        _isRunning = false;
                    }
                }

                if (_now() >= giveUp)
                {
                    _logging.Info($"Background run: gave up on job '{jobId}'; it stays due.");
                    return false;
                }

                await _delay(TimeSpan.FromMinutes(1), _stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void FlushHeldMessages()
    {
        try
        {
            _notifications?.FlushHeld();
        }
        catch (Exception ex)
        {
            _logging.Warn($"Showing held notifications failed ({ex.Message}).");
        }
    }

    private IReadOnlyList<IAutomationJob> SafeJobs()
    {
        try
        {
            return _jobs();
        }
        catch (Exception ex)
        {
            _logging.Error("Reading the automation jobs failed", ex);
            return [];
        }
    }

    /// <summary>Why no due job may start now, or null when none is held back. The network probes are COM (the metered
    /// check activates NetworkListManager), so they run off the dispatcher: a slow or hung network stack must not
    /// stall the window. The tick counts as running while they wait, so a slow probe cannot start a second run.</summary>
    private async Task<string?> BlockingReasonAsync()
    {
        var conditions = _settings.Current.Automation.Conditions;
        if (conditions.OnlyOnAc && !_isOnAc())
            return "on battery";

        string? reason;
        try
        {
            reason = await Task.Run(() =>
            {
                if (conditions.QuietWhileBusy && _isUserBusy())
                    return "the user is busy";

                if (conditions.RespectMetered && _isMetered())
                    return "metered connection";

                // Right after resume from sleep the tick usually fires before the network is back: every network
                // source would fail, yet the run would count as done. Like the other reasons, the job stays due.
                return _isOnline() ? null : "no internet connection";
            });
        }
        catch (Exception ex)
        {
            _logging.Warn($"Automation: the condition probe failed ({ex.Message}); treated as clear.");
            reason = null;
        }

        return reason;
    }

    private void LogSkip(string jobId, string reason)
    {
        if (_skipReasons.TryGetValue(jobId, out var known) && known == reason)
            return;

        _skipReasons[jobId] = reason;
        _logging.Info($"Automation job '{jobId}' skipped: {reason}; it stays due.");
    }

    /// <summary>Runs one job and records it. A job that throws still counts as run, so a persistent failure is retried
    /// once per schedule step, not on every tick; one that stepped aside stays due.</summary>
    private async Task<bool> RunJobAsync(IAutomationJob job)
    {
        _skipReasons.Remove(job.Id, out var previous);
        var wasSteppingAside = previous == SteppedAside;
        var ran = true;
        try
        {
            if (!wasSteppingAside)
                _logging.Info($"Automation job '{job.Id}' starting.");
            ran = await job.RunAsync(_stop.Token);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            // A scheduled run failing must never take the app down.
            _logging.Error($"Automation job '{job.Id}' failed", ex);
        }

        if (ran)
        {
            _state.SetLastRun(job.Id, _now());
            return true;
        }

        // Said once while it keeps stepping aside, not once a minute.
        if (wasSteppingAside)
            _skipReasons[job.Id] = SteppedAside;
        else
            LogSkip(job.Id, SteppedAside);
        return false;
    }

    public void Dispose()
    {
        _timer.Stop();
        _firstTick.Stop();
        _stop.Cancel();
        _stop.Dispose();
    }
}

internal static class PowerStatus
{
    public static bool IsOnAcPower()
    {
        try
        {
            return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                != System.Windows.Forms.PowerLineStatus.Offline;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException)
        {
            // unknown power state: treat as mains so a run is never silently skipped forever
            return true;
        }
    }
}
