using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

/// <summary>The service starts at most one elevated worker per account at a time and waits between starts (fake clock, no process).</summary>
public sealed class WorkerStartLimiterTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const string Other = "S-1-5-21-1-2-3-1002";

    private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly HashSet<int> _alive = [];

    private WorkerStartLimiter Limiter() => new(() => _now, (pid, _) => _alive.Contains(pid));

    private static LaunchResult Started(int pid) => new(pid, NotStarted.None);

    [Fact]
    public void The_first_start_of_an_account_is_allowed()
    {
        Assert.True(Limiter().TryReserve(Sid));
    }

    [Fact]
    public void A_second_start_inside_the_cooldown_is_refused_even_when_the_worker_ended()
    {
        var limiter = Limiter();
        Assert.True(limiter.TryReserve(Sid));
        limiter.Complete(Sid, Started(100));

        _now += WorkerStartLimiter.Cooldown - TimeSpan.FromSeconds(1);

        Assert.False(limiter.TryReserve(Sid));
    }

    [Fact]
    public void After_the_cooldown_a_new_start_needs_the_old_worker_gone()
    {
        var limiter = Limiter();
        limiter.TryReserve(Sid);
        limiter.Complete(Sid, Started(100));
        _alive.Add(100);
        _now += WorkerStartLimiter.Cooldown + TimeSpan.FromSeconds(1);

        Assert.False(limiter.TryReserve(Sid));

        _alive.Clear();

        Assert.True(limiter.TryReserve(Sid));
    }

    [Fact]
    public void A_wall_clock_set_back_or_forward_does_not_change_a_cooldown()
    {
        var wall = _now;
        var monotonic = TimeSpan.FromHours(5);
        var limiter = new WorkerStartLimiter(() => wall, () => monotonic, (pid, _) => _alive.Contains(pid));
        Assert.True(limiter.TryReserve(Sid));
        limiter.Complete(Sid, Started(100));

        // The user sets the clock a day forward: the cooldown is not over.
        wall += TimeSpan.FromDays(1);
        monotonic += WorkerStartLimiter.Cooldown - TimeSpan.FromSeconds(1);
        Assert.False(limiter.TryReserve(Sid));

        // And back: real time passing is what ends it.
        wall -= TimeSpan.FromDays(3);
        monotonic += TimeSpan.FromSeconds(2);
        Assert.True(limiter.TryReserve(Sid));
    }

    [Fact]
    public void Two_requests_at_once_cannot_both_start()
    {
        var limiter = Limiter();

        Assert.True(limiter.TryReserve(Sid));
        Assert.False(limiter.TryReserve(Sid));
    }

    [Fact]
    public void A_start_that_failed_gives_the_slot_back_after_the_short_cooldown()
    {
        var limiter = Limiter();
        limiter.TryReserve(Sid);
        limiter.Complete(Sid, LaunchResult.Refused(NotStarted.NoSession));
        _now += WorkerStartLimiter.FailureCooldown;

        Assert.True(limiter.TryReserve(Sid));
    }

    [Fact]
    public void A_refused_start_still_blocks_the_next_one_for_the_cooldown()
    {
        var limiter = Limiter();
        Assert.True(limiter.TryReserve(Sid));
        limiter.Complete(Sid, LaunchResult.Refused(NotStarted.NoSession));

        Assert.False(limiter.TryReserve(Sid));

        _now += WorkerStartLimiter.FailureCooldown - TimeSpan.FromSeconds(1);
        Assert.False(limiter.TryReserve(Sid));

        _now += TimeSpan.FromSeconds(1);
        Assert.True(limiter.TryReserve(Sid));
    }

    [Fact]
    public void A_refused_start_does_not_block_another_account()
    {
        var limiter = Limiter();
        limiter.TryReserve(Sid);
        limiter.Complete(Sid, LaunchResult.Refused(NotStarted.NoSession));

        Assert.True(limiter.TryReserve(Other));
    }

    [Fact]
    public void Accounts_do_not_limit_each_other()
    {
        var limiter = Limiter();
        limiter.TryReserve(Sid);
        limiter.Complete(Sid, Started(100));

        Assert.True(limiter.TryReserve(Other));
    }

    [Fact]
    public void A_busy_refusal_is_reported_to_the_app_as_busy()
    {
        Assert.Equal(ServiceControlProtocol.ErrorBusy, ServiceControlProtocol.ErrorFor(NotStarted.Busy));
    }
}
