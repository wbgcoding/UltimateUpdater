using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>A UTC clock whose timers fire only when the test moves time forward.</summary>
internal sealed class ReminderClock(DateTimeOffset start) : TimeProvider
{
    private readonly List<ReminderTimer> _timers = [];
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public int CreatedTimers => _timers.Count;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ReminderTimer(callback, state, _now + dueTime);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        _now += by;
        foreach (var timer in _timers.Where(t => !t.Disposed && t.DueAt <= _now).ToList())
            timer.Fire();
    }

    private sealed class ReminderTimer(TimerCallback callback, object? state, DateTimeOffset dueAt) : ITimer
    {
        public DateTimeOffset DueAt { get; } = dueAt;

        public bool Disposed { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>The one-shot restart reminder itself: when "this evening" is and that a reminder fires once.</summary>
public class RebootReminderTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Remind_hour_fires_once()
    {
        var clock = new ReminderClock(Noon);
        using var reminder = new RebootReminder(clock);
        var fired = 0;

        reminder.Schedule(clock.GetUtcNow() + RebootReminder.Hour, () => fired++);
        Assert.True(reminder.IsPending);
        Assert.Equal(Noon.AddHours(1), reminder.DueAt);

        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(0, fired);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, fired);
        Assert.False(reminder.IsPending);

        clock.Advance(TimeSpan.FromHours(5));
        Assert.Equal(1, fired);
    }

    [Fact]
    public void A_new_reminder_replaces_the_old_one()
    {
        var clock = new ReminderClock(Noon);
        using var reminder = new RebootReminder(clock);
        var first = 0;
        var second = 0;

        reminder.Schedule(Noon.AddHours(1), () => first++);
        reminder.Schedule(Noon.AddHours(2), () => second++);
        clock.Advance(TimeSpan.FromHours(3));

        Assert.Equal(0, first);
        Assert.Equal(1, second);
    }

    [Fact]
    public void A_cancelled_reminder_never_fires()
    {
        var clock = new ReminderClock(Noon);
        using var reminder = new RebootReminder(clock);
        var fired = 0;

        reminder.Schedule(Noon.AddHours(1), () => fired++);
        reminder.Cancel();
        clock.Advance(TimeSpan.FromHours(2));

        Assert.Equal(0, fired);
        Assert.Null(reminder.DueAt);
    }

    [Fact]
    public void Evening_before_seven_means_today_at_eight()
    {
        var morning = new DateTimeOffset(2026, 12, 6, 9, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.Zero), RebootReminder.EveningAfter(morning, TimeZoneInfo.Utc));

        // Exactly 19:00 is not past 19:00.
        var seven = new DateTimeOffset(2026, 12, 6, 19, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.Zero), RebootReminder.EveningAfter(seven, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Evening_after_seven_means_tomorrow()
    {
        var late = new DateTimeOffset(2026, 12, 6, 19, 1, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 20, 0, 0, TimeSpan.Zero), RebootReminder.EveningAfter(late, TimeZoneInfo.Utc));

        var night = new DateTimeOffset(2026, 12, 6, 23, 50, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 20, 0, 0, TimeSpan.Zero), RebootReminder.EveningAfter(night, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Evening_is_counted_in_the_local_time_zone()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("plus-two", TimeSpan.FromHours(2), "plus-two", "plus-two");
        // 18:30 UTC is 20:30 there, past 19:00 local: tomorrow 20:00 local = 18:00 UTC.
        var now = new DateTimeOffset(2026, 12, 6, 18, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 18, 0, 0, TimeSpan.Zero), RebootReminder.EveningAfter(now, zone));
    }
}
