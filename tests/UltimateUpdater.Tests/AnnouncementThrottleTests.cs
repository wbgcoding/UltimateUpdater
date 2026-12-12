namespace UltimateUpdater.Tests;

public sealed class AnnouncementThrottleTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void First_item_announces()
    {
        var throttle = new AnnouncementThrottle();

        Assert.False(throttle.ShouldAnnounceProgress(0, 40, Start));
        Assert.True(throttle.ShouldAnnounceProgress(1, 40, Start));
    }

    [Fact]
    public void Quarter_steps_announce()
    {
        var throttle = new AnnouncementThrottle();
        Assert.True(throttle.ShouldAnnounceProgress(1, 8, Start));          // 12 %
        Assert.True(throttle.ShouldAnnounceProgress(2, 8, Start.AddSeconds(1)));   // 25 %: next step
        Assert.False(throttle.ShouldAnnounceProgress(3, 8, Start.AddSeconds(2)));  // 37 %: same step
        Assert.True(throttle.ShouldAnnounceProgress(4, 8, Start.AddSeconds(3)));   // 50 %
        Assert.True(throttle.ShouldAnnounceProgress(6, 8, Start.AddSeconds(4)));   // 75 %
    }

    [Fact]
    public void Ten_seconds_announce()
    {
        var throttle = new AnnouncementThrottle();
        Assert.True(throttle.ShouldAnnounceProgress(1, 100, Start));

        Assert.False(throttle.ShouldAnnounceProgress(2, 100, Start.AddSeconds(9.9)));
        Assert.True(throttle.ShouldAnnounceProgress(2, 100, Start.AddSeconds(10)));
        Assert.False(throttle.ShouldAnnounceProgress(3, 100, Start.AddSeconds(19)));
    }

    [Fact]
    public void Nothing_in_between()
    {
        var throttle = new AnnouncementThrottle();
        Assert.True(throttle.ShouldAnnounceProgress(1, 10, Start));

        Assert.False(throttle.ShouldAnnounceProgress(1, 10, Start.AddSeconds(5)));
        Assert.False(throttle.ShouldAnnounceProgress(2, 10, Start.AddSeconds(6)));
    }

    [Fact]
    public void Reset_starts_a_new_run_with_its_first_item()
    {
        var throttle = new AnnouncementThrottle();
        Assert.True(throttle.ShouldAnnounceProgress(3, 4, Start));
        throttle.Reset();

        Assert.True(throttle.ShouldAnnounceProgress(1, 4, Start.AddSeconds(1)));
    }

    [Fact]
    public void The_clock_overload_reads_the_time_provider()
    {
        var clock = new StepClock(Start);
        var throttle = new AnnouncementThrottle(clock);
        Assert.True(throttle.ShouldAnnounceProgress(1, 100));

        clock.Now = clock.Now.AddSeconds(10);
        Assert.True(throttle.ShouldAnnounceProgress(2, 100));
    }

    private sealed class StepClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
