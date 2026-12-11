using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

public class ServiceSchedulerTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private static readonly DateTimeOffset Start = new(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeConfig : IServiceConfigSource
    {
        public List<ServiceUserConfig> Users { get; } = [];

        public IReadOnlyList<ServiceUserConfig> LoadAll() => Users.ToList();
    }

    private sealed class FakeLauncher : ISessionLauncher
    {
        public ServiceSession? Session { get; set; } = new(null);

        public bool Succeeds { get; set; } = true;

        public List<(string Sid, string JobId)> Launched { get; } = [];

        public ServiceSession? FindSession(string sid) => Session;

        public bool Launch(string sid, string jobId)
        {
            Launched.Add((sid, jobId));
            return Succeeds;
        }
    }

    private sealed class MemoryStore : IServiceStateStore
    {
        public ServiceState State { get; set; } = new();

        public int Saves { get; private set; }

        public ServiceState Load() => State;

        public bool Save(ServiceState state)
        {
            Saves++;
            State = state;
            return true;
        }
    }

    private static ServiceJob Job(string id, AutomationSchedule schedule) => new() { JobId = id, Schedule = schedule };

    private static AutomationSchedule Every(int hours) => new() { Kind = ScheduleKind.Interval, IntervalHours = hours };

    private static (ServiceScheduler Scheduler, FakeClock Clock, FakeConfig Config, FakeLauncher Launcher, MemoryStore Store) Build(
        params ServiceJob[] jobs)
    {
        var clock = new FakeClock(Start);
        var config = new FakeConfig();
        config.Users.Add(new ServiceUserConfig(Sid, new ServiceConfig { StartupDelayMinutes = 2, Jobs = [.. jobs] }));
        var launcher = new FakeLauncher();
        var store = new MemoryStore();
        return (new ServiceScheduler(config, launcher, store, ServiceLog.Silent, clock, TimeZoneInfo.Utc), clock, config, launcher, store);
    }

    [Fact]
    public void An_interval_job_wakes_once_per_interval()
    {
        var (scheduler, clock, _, launcher, _) = Build(Job("scan", Every(2)));

        Assert.Equal(1, scheduler.Tick());

        clock.Now = Start.AddMinutes(60);
        Assert.Equal(0, scheduler.Tick());
        clock.Now = Start.AddMinutes(119);
        Assert.Equal(0, scheduler.Tick());
        clock.Now = Start.AddMinutes(121);
        Assert.Equal(1, scheduler.Tick());

        Assert.Equal(2, launcher.Launched.Count);
        Assert.All(launcher.Launched, launch => Assert.Equal(("S-1-5-21-1-2-3-1001", "scan"), launch));
    }

    [Fact]
    public void A_job_with_no_active_session_stays_due_and_runs_after_a_logon_plus_the_delay()
    {
        var (scheduler, clock, _, launcher, _) = Build(Job("scan", Every(24)));
        launcher.Session = null;

        Assert.Equal(0, scheduler.Tick());
        clock.Now = Start.AddHours(5);
        Assert.Equal(0, scheduler.Tick());

        // the account signs in; its two-minute start delay holds the job back
        launcher.Session = new ServiceSession(clock.Now);
        Assert.Equal(0, scheduler.Tick());
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Equal(0, scheduler.Tick());

        clock.Now = clock.Now.AddMinutes(1.5);
        Assert.Equal(1, scheduler.Tick());
        Assert.Single(launcher.Launched);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("scan --elevated-worker")]
    [InlineData("SCAN")]
    [InlineData("")]
    [InlineData("cleanup-")]
    [InlineData("unknown")]
    public void A_job_id_that_fails_the_background_pattern_is_never_launched(string id)
    {
        var (scheduler, _, _, launcher, _) = Build(Job(id, Every(1)));

        Assert.Equal(0, scheduler.Tick());
        Assert.Empty(launcher.Launched);
    }

    [Fact]
    public void A_failed_launch_is_retried_only_after_the_back_off_and_does_not_count_as_a_wake()
    {
        var (scheduler, clock, _, launcher, store) = Build(Job("update", Every(24)));
        launcher.Succeeds = false;

        Assert.Equal(0, scheduler.Tick());
        clock.Now = Start.AddMinutes(5);
        Assert.Equal(0, scheduler.Tick());
        Assert.Single(launcher.Launched);

        launcher.Succeeds = true;
        clock.Now = Start.AddMinutes(11);
        Assert.Equal(1, scheduler.Tick());
        Assert.Equal(2, launcher.Launched.Count);
        Assert.Equal(clock.Now, store.State.LastWake[Sid]["update"]);
    }

    [Fact]
    public void An_off_schedule_never_wakes_and_a_daily_one_wakes_once_per_slot()
    {
        var (scheduler, clock, _, _, _) = Build(
            Job("scan", new AutomationSchedule { Kind = ScheduleKind.Off }),
            Job("update", new AutomationSchedule { Kind = ScheduleKind.Daily, TimeOfDay = "09:00" }));

        // 08:00: yesterday's slot counts for a never-seen job, the off job never wakes
        Assert.Equal(1, scheduler.Tick());

        // 10:00: today's 09:00 slot has passed since the last wake, so once more; then nothing until the retry floor
        clock.Now = Start.AddHours(2);
        Assert.Equal(1, scheduler.Tick());
        clock.Now = Start.AddHours(2.5);
        Assert.Equal(0, scheduler.Tick());
        clock.Now = Start.AddHours(25);
        Assert.Equal(1, scheduler.Tick());
    }

    [Fact]
    public void A_daily_job_is_started_again_after_the_retry_floor_when_the_copy_may_have_given_up()
    {
        var (scheduler, clock, _, launcher, store) = Build(Job("update", new AutomationSchedule { Kind = ScheduleKind.Daily, TimeOfDay = "08:00" }));

        Assert.Equal(1, scheduler.Tick());
        clock.Now = Start.AddMinutes(59);
        Assert.Equal(0, scheduler.Tick());

        clock.Now = Start.AddMinutes(61);
        Assert.Equal(1, scheduler.Tick());
        Assert.Equal(2, launcher.Launched.Count);
        Assert.Equal(2, store.State.Attempts[Sid]["update"]);
        Assert.Equal(clock.Now, store.State.LastWake[Sid]["update"]);
    }

    [Fact]
    public void The_retries_of_one_slot_are_capped_and_a_new_slot_starts_the_count_over()
    {
        var (scheduler, clock, _, launcher, store) = Build(Job("update", new AutomationSchedule { Kind = ScheduleKind.Daily, TimeOfDay = "08:00" }));

        var started = scheduler.Tick();
        for (var hour = 1; hour <= 12; hour++)
        {
            clock.Now = Start.AddHours(hour).AddMinutes(1);
            started += scheduler.Tick();
        }

        Assert.Equal(1 + ServiceScheduler.MaxRetries, started);

        clock.Now = Start.AddHours(24).AddMinutes(1);
        Assert.Equal(1, scheduler.Tick());
        Assert.Equal(1, store.State.Attempts[Sid]["update"]);
        Assert.Equal(2 + ServiceScheduler.MaxRetries, launcher.Launched.Count);
    }

    [Fact]
    public void An_interval_job_is_never_started_again_inside_its_interval()
    {
        var (scheduler, clock, _, launcher, _) = Build(Job("scan", Every(6)));

        Assert.Equal(1, scheduler.Tick());
        clock.Now = Start.AddHours(3);
        Assert.Equal(0, scheduler.Tick());
        Assert.Single(launcher.Launched);
    }

    [Fact]
    public void The_state_is_saved_only_when_something_changed_and_forgets_removed_jobs()
    {
        var (scheduler, clock, config, _, store) = Build(Job("scan", Every(24)), Job("update", Every(24)));

        scheduler.Tick();
        Assert.Equal(1, store.Saves);
        scheduler.Tick();
        Assert.Equal(1, store.Saves);

        config.Users[0].Config.Jobs.RemoveAll(job => job.JobId == "update");
        clock.Now = Start.AddMinutes(1);
        scheduler.Tick();
        Assert.Equal(2, store.Saves);
        Assert.Equal("scan", Assert.Single(store.State.LastWake[Sid]).Key);

        config.Users.Clear();
        scheduler.Tick();
        Assert.Empty(store.State.LastWake);
    }

    [Fact]
    public void A_wake_survives_a_restart_through_the_stored_state()
    {
        var (scheduler, clock, config, launcher, store) = Build(Job("scan", Every(24)));
        scheduler.Tick();

        var restarted = new ServiceScheduler(config, launcher, store, ServiceLog.Silent, clock, TimeZoneInfo.Utc);
        clock.Now = Start.AddHours(1);

        Assert.Equal(0, restarted.Tick());
        Assert.Single(launcher.Launched);
    }

    [Fact]
    public void A_throwing_config_source_or_launcher_never_ends_the_loop()
    {
        var clock = new FakeClock(Start);
        var scheduler = new ServiceScheduler(new ThrowingConfig(), new FakeLauncher(), new MemoryStore(), ServiceLog.Silent, clock);

        Assert.Equal(0, scheduler.Tick());
    }

    private sealed class ThrowingConfig : IServiceConfigSource
    {
        public IReadOnlyList<ServiceUserConfig> LoadAll() => throw new InvalidOperationException("broken");
    }
}
