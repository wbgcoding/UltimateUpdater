using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

/// <summary>
/// The shared timer starts what is due, one job at a time, and holds a job back on battery, on a metered or missing
/// connection and while the user is busy. Every probe and the clock are injected, never the real machine state, so
/// these never depend on the host that runs them. Only the scheduled TICK is gated here; a scan the user starts by
/// hand goes through a separate command that never touches <see cref="AutomationScheduler"/>.
/// </summary>
public sealed class AutomationSchedulerTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly string _dir = TestTempRun.Create("wu-automation-scheduler-");
    private readonly List<string> _lines = [];
    private readonly LoggingService _logging;
    private readonly SettingsService _settings;
    private readonly AutomationStateStore _state;

    private DateTimeOffset _now = Start;
    private bool _metered;
    private bool _online = true;
    private bool _onAc = true;
    private bool _busy;
    private IReadOnlyList<IAutomationJob> _jobs = [];

    public AutomationSchedulerTests()
    {
        _logging = new LoggingService(line => { lock (_lines) _lines.Add(line); });
        _settings = new SettingsService(_logging, Path.Combine(_dir, "settings.json"));
        _state = new AutomationStateStore(_logging, Path.Combine(_dir, "automation-state.json"));
    }

    public void Dispose()
    {
        QuietMode.OverrideForTest = null;
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private AutomationScheduler NewScheduler(
        NotificationService? notifications = null, Func<bool>? isMetered = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(_settings, _logging, _state, () => _jobs, notifications,
            isMetered: isMetered ?? (() => _metered), isOnline: () => _online, isOnAc: () => _onAc,
            isUserBusy: () => _busy, now: () => _now, logonTime: () => Start.AddHours(-1), delay: delay);

    private static AutomationSchedule EveryDay() => new() { Kind = ScheduleKind.Interval, IntervalHours = 24 };

    private IAutomationJob Job(string id, Func<Task<bool>> run, AutomationSchedule? schedule = null) =>
        new DelegateAutomationJob(id, schedule ?? EveryDay(), _ => run());

    private IAutomationJob CountingJob(string id, int[] counter) =>
        Job(id, () =>
        {
            counter[0]++;
            return Task.FromResult(true);
        });

    private int InfoLinesAbout(string word)
    {
        _logging.Flush();
        lock (_lines)
            return _lines.Count(line => line.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_due_job_is_skipped_while_the_connection_is_metered()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _metered = true;

        await NewScheduler().TickAsync();

        Assert.Equal(0, ran[0]);
    }

    [Fact]
    public async Task A_due_job_runs_when_the_connection_is_not_metered()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];

        await NewScheduler().TickAsync();

        Assert.Equal(1, ran[0]);
        Assert.Equal(_now, _state.GetLastRun("scan"));
    }

    /// <summary>The toggle this test guards (<see cref="AutomationConditions.RespectMetered"/>) defaults on;
    /// turning it off lets the automatic run go ahead on a metered connection anyway.</summary>
    [Fact]
    public async Task Turning_off_RespectMetered_runs_the_job_even_while_metered()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _metered = true;
        _settings.Current.Automation.Conditions.RespectMetered = false;

        await NewScheduler().TickAsync();

        Assert.Equal(1, ran[0]);
    }

    /// <summary>The tick comes every minute and the job stays due the whole time the connection is metered, so the
    /// skip must be said once, not once a minute.</summary>
    [Fact]
    public async Task Skipping_on_a_metered_connection_is_logged_once_not_on_every_tick()
    {
        _jobs = [CountingJob("scan", new[] { 0 })];
        _metered = true;
        var scheduler = NewScheduler();

        await scheduler.TickAsync();
        await scheduler.TickAsync();
        await scheduler.TickAsync();

        // The log folds identical neighbours into a counter line once anything else is written; that counter is
        // the proof the skip was reported more than once.
        _logging.Info("something else happened");

        Assert.Equal(1, InfoLinesAbout("metered"));
        Assert.Equal(0, InfoLinesAbout("same as above"));
    }

    [Fact]
    public async Task The_skip_is_logged_again_after_the_job_ran_in_between()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        var scheduler = NewScheduler();

        _metered = true;
        await scheduler.TickAsync();
        _metered = false;
        await scheduler.TickAsync();
        Assert.Equal(1, ran[0]);

        // A day later it is due again, on a metered connection.
        _now = _now.AddHours(25);
        _metered = true;
        await scheduler.TickAsync();

        Assert.Equal(2, InfoLinesAbout("metered"));
    }

    /// <summary>The metered check is a COM call; on the UI thread a hung network stack would stall the window, so it
    /// must run on a worker thread.</summary>
    [Fact]
    public async Task The_metered_check_runs_off_the_calling_thread()
    {
        var callerThread = Environment.CurrentManagedThreadId;
        var probeThread = -1;
        _jobs = [CountingJob("scan", new[] { 0 })];
        var scheduler = NewScheduler(isMetered: () =>
        {
            probeThread = Environment.CurrentManagedThreadId;
            return false;
        });

        await scheduler.TickAsync();

        Assert.NotEqual(-1, probeThread);
        Assert.NotEqual(callerThread, probeThread);
    }

    [Fact]
    public async Task A_job_without_an_internet_connection_stays_due_and_runs_when_it_returns()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        var scheduler = NewScheduler();

        _online = false;
        await scheduler.TickAsync();
        await scheduler.TickAsync();
        Assert.Equal(0, ran[0]);
        Assert.Null(_state.GetLastRun("scan"));
        Assert.Equal(1, InfoLinesAbout("no internet"));

        _online = true;
        await scheduler.TickAsync();
        Assert.Equal(1, ran[0]);
    }

    /// <summary>A job that stepped aside (an install was still running) did not run, so its schedule is not
    /// restarted: the next tick tries again instead of a whole step later.</summary>
    [Fact]
    public async Task A_job_that_stepped_aside_stays_due_for_the_next_tick()
    {
        var calls = 0;
        var runs = false;
        _jobs = [Job("scan", () =>
        {
            calls++;
            return Task.FromResult(runs);
        })];
        var scheduler = NewScheduler();

        await scheduler.TickAsync();
        Assert.Equal(1, calls);
        Assert.Null(_state.GetLastRun("scan"));

        runs = true;
        await scheduler.TickAsync();
        Assert.Equal(2, calls);

        // This one did run, so the schedule restarts and the next tick has nothing due.
        await scheduler.TickAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_restart_does_not_reset_the_interval_because_the_state_file_decides()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _state.SetLastRun("scan", _now.AddHours(-1));

        await NewScheduler().TickAsync();
        Assert.Equal(0, ran[0]);

        // A second scheduler is a restarted app: it reads the same stored last run.
        _now = _now.AddHours(24);
        await NewScheduler().TickAsync();
        Assert.Equal(1, ran[0]);
    }

    [Fact]
    public async Task OnlyOnAc_on_battery_does_not_run_stays_due_and_runs_when_the_charger_is_back()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _settings.Current.Automation.Conditions.OnlyOnAc = true;
        var scheduler = NewScheduler();

        _onAc = false;
        await scheduler.TickAsync();
        await scheduler.TickAsync();
        Assert.Equal(0, ran[0]);
        Assert.Null(_state.GetLastRun("scan"));
        Assert.Equal(1, InfoLinesAbout("battery"));

        _onAc = true;
        await scheduler.TickAsync();
        Assert.Equal(1, ran[0]);
    }

    [Fact]
    public async Task A_busy_user_defers_the_job_until_they_are_free()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        var scheduler = NewScheduler();

        _busy = true;
        await scheduler.TickAsync();
        Assert.Equal(0, ran[0]);

        _busy = false;
        await scheduler.TickAsync();
        Assert.Equal(1, ran[0]);
    }

    [Fact]
    public async Task With_QuietWhileBusy_off_a_busy_user_does_not_hold_the_job_back()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _busy = true;
        _settings.Current.Automation.Conditions.QuietWhileBusy = false;

        await NewScheduler().TickAsync();

        Assert.Equal(1, ran[0]);
    }

    [Fact]
    public async Task Two_due_jobs_run_one_after_the_other_never_together()
    {
        var order = new List<string>();
        var running = 0;
        var overlapped = false;

        IAutomationJob Slow(string id) => Job(id, async () =>
        {
            if (++running > 1)
                overlapped = true;
            order.Add(id);
            await Task.Delay(20);
            running--;
            return true;
        });

        _jobs = [Slow("scan"), Slow("update")];

        await NewScheduler().TickAsync();

        Assert.Equal(["scan", "update"], order);
        Assert.False(overlapped);
        Assert.NotNull(_state.GetLastRun("scan"));
        Assert.NotNull(_state.GetLastRun("update"));
    }

    [Fact]
    public async Task The_job_that_became_due_first_runs_first()
    {
        var order = new List<string>();
        IAutomationJob Recording(string id, AutomationSchedule schedule) => Job(id, () =>
        {
            order.Add(id);
            return Task.FromResult(true);
        }, schedule);

        // Both ran before; "early" was due 10 hours ago, "late" 2 hours ago.
        _state.SetLastRun("early", _now.AddHours(-34));
        _state.SetLastRun("late", _now.AddHours(-26));
        _jobs = [Recording("late", EveryDay()), Recording("early", EveryDay())];

        await NewScheduler().TickAsync();

        Assert.Equal(["early", "late"], order);
    }

    [Fact]
    public async Task A_job_that_throws_still_counts_as_run_so_it_is_not_retried_every_tick()
    {
        var calls = 0;
        _jobs = [Job("scan", () =>
        {
            calls++;
            throw new InvalidOperationException("boom");
        })];
        var scheduler = NewScheduler();

        await scheduler.TickAsync();
        await scheduler.TickAsync();

        Assert.Equal(1, calls);
        Assert.NotNull(_state.GetLastRun("scan"));
    }

    [Fact]
    public async Task The_job_list_is_read_again_on_every_tick()
    {
        var ran = new[] { 0 };
        var scheduler = NewScheduler();

        await scheduler.TickAsync();
        Assert.Equal(0, ran[0]);

        _jobs = [CountingJob("scan", ran)];
        await scheduler.TickAsync();
        Assert.Equal(1, ran[0]);
    }

    [Fact]
    public async Task A_job_with_the_schedule_off_never_runs_on_a_tick()
    {
        var ran = new[] { 0 };
        _jobs = [Job("scan", () =>
        {
            ran[0]++;
            return Task.FromResult(true);
        }, new AutomationSchedule { Kind = ScheduleKind.Off })];

        await NewScheduler().TickAsync();

        Assert.Equal(0, ran[0]);
    }

    [Fact]
    public async Task A_tray_start_waits_the_startup_delay_before_it_runs_the_job()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _settings.Current.Automation.StartupDelayMinutes = 5;
        var waited = new List<TimeSpan>();
        var gate = new TaskCompletionSource();
        var scheduler = NewScheduler(delay: (span, _) =>
        {
            waited.Add(span);
            return gate.Task;
        });

        var start = scheduler.RunAtStartAsync("scan");

        Assert.Equal([TimeSpan.FromMinutes(5)], waited);
        Assert.Equal(0, ran[0]);
        Assert.False(start.IsCompleted);

        gate.SetResult();
        await start;

        Assert.Equal(1, ran[0]);
    }

    [Fact]
    public async Task A_tray_start_without_a_delay_runs_at_once()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _settings.Current.Automation.StartupDelayMinutes = 0;
        var scheduler = NewScheduler(delay: (_, _) => throw new InvalidOperationException("no wait expected"));

        await scheduler.RunAtStartAsync("scan");

        Assert.Equal(1, ran[0]);
    }

    [Fact]
    public async Task A_tray_start_leaves_a_job_alone_that_ran_within_its_schedule()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _settings.Current.Automation.StartupDelayMinutes = 0;
        _state.SetLastRun("scan", _now.AddHours(-2));

        await NewScheduler().RunAtStartAsync("scan");

        Assert.Equal(0, ran[0]);
    }

    [Fact]
    public async Task A_tray_start_runs_a_job_without_a_schedule_because_starting_with_the_app_was_asked_for()
    {
        var ran = new[] { 0 };
        _jobs = [Job("scan", () =>
        {
            ran[0]++;
            return Task.FromResult(true);
        }, new AutomationSchedule { Kind = ScheduleKind.Off })];
        _settings.Current.Automation.StartupDelayMinutes = 0;

        await NewScheduler().RunAtStartAsync("scan");

        Assert.Equal(1, ran[0]);
    }

    [Fact]
    public async Task Every_tick_lets_held_notifications_out_once_the_user_is_free()
    {
        var raised = 0;
        var notifications = new NotificationService(_settings, _logging, _state) { RaiseWithoutApplicationForTest = true };
        notifications.NotificationRequested += (_, _) => raised++;
        var scheduler = NewScheduler(notifications);

        QuietMode.OverrideForTest = () => true;
        notifications.NotifyRebootNeeded(1);
        await scheduler.TickAsync();
        Assert.Equal(0, raised);

        QuietMode.OverrideForTest = () => false;
        await scheduler.TickAsync();
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task A_background_run_runs_a_due_job_once_and_records_it()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];

        var result = await NewScheduler().RunDueJobAsync("scan", TimeSpan.FromHours(4));

        Assert.True(result);
        Assert.Equal(1, ran[0]);
        Assert.Equal(_now, _state.GetLastRun("scan"));
    }

    [Fact]
    public async Task A_background_run_leaves_a_job_alone_that_is_not_due_or_unknown()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _state.SetLastRun("scan", _now.AddHours(-1));

        Assert.False(await NewScheduler().RunDueJobAsync("scan", TimeSpan.FromHours(4)));
        Assert.False(await NewScheduler().RunDueJobAsync("update", TimeSpan.FromHours(4)));

        Assert.Equal(0, ran[0]);
    }

    [Fact]
    public async Task A_background_run_looks_again_every_minute_while_on_battery_and_runs_once_it_is_free()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _settings.Current.Automation.Conditions.OnlyOnAc = true;
        _onAc = false;
        var waits = new List<TimeSpan>();
        var scheduler = NewScheduler(delay: (span, _) =>
        {
            waits.Add(span);
            _now += span;
            if (waits.Count == 3)
                _onAc = true;
            return Task.CompletedTask;
        });

        var result = await scheduler.RunDueJobAsync("scan", TimeSpan.FromHours(4));

        Assert.True(result);
        Assert.Equal(1, ran[0]);
        Assert.Equal(3, waits.Count);
        Assert.All(waits, span => Assert.Equal(TimeSpan.FromMinutes(1), span));
    }

    [Fact]
    public async Task A_background_run_gives_up_after_the_longest_wait_and_leaves_the_job_due()
    {
        var ran = new[] { 0 };
        _jobs = [CountingJob("scan", ran)];
        _metered = true;
        var scheduler = NewScheduler(delay: (span, _) =>
        {
            _now += span;
            return Task.CompletedTask;
        });

        var result = await scheduler.RunDueJobAsync("scan", TimeSpan.FromMinutes(10));

        Assert.False(result);
        Assert.Equal(0, ran[0]);
        Assert.Null(_state.GetLastRun("scan"));
    }

    [Fact]
    public async Task A_background_run_of_a_sign_in_job_waits_the_startup_delay_first()
    {
        var ran = new[] { 0 };
        _jobs = [Job("startup-guard", () =>
        {
            ran[0]++;
            return Task.FromResult(true);
        }, new AutomationSchedule { Kind = ScheduleKind.AtLogon, LogonDelayMinutes = 0 })];
        _settings.Current.Automation.StartupDelayMinutes = 5;
        var waited = new List<TimeSpan>();

        var result = await NewScheduler(delay: (span, _) =>
        {
            waited.Add(span);
            return Task.CompletedTask;
        }).RunDueJobAsync("startup-guard", TimeSpan.FromHours(4));

        Assert.True(result);
        Assert.Equal([TimeSpan.FromMinutes(5)], waited);
    }
}
