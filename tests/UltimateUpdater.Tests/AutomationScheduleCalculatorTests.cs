using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

public class AutomationScheduleCalculatorTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Berlin.GetUtcOffset(local));
    }

    private static AutomationSchedule Interval(int hours) => new() { Kind = ScheduleKind.Interval, IntervalHours = hours };

    private static AutomationSchedule Daily(string time) => new() { Kind = ScheduleKind.Daily, TimeOfDay = time };

    private static AutomationSchedule Weekly(DayOfWeek day, string time) =>
        new() { Kind = ScheduleKind.Weekly, Day = day, TimeOfDay = time };

    [Fact]
    public void Off_is_never_due()
    {
        var schedule = new AutomationSchedule { Kind = ScheduleKind.Off };
        var now = At(2026, 12, 7, 9, 0);

        Assert.Null(AutomationScheduleCalculator.NextDue(schedule, null, now, null, Berlin));
        Assert.False(AutomationScheduleCalculator.IsDue(schedule, null, now, null, Berlin));
    }

    [Fact]
    public void An_interval_that_never_ran_is_due_at_once()
    {
        var now = At(2026, 12, 7, 9, 0);

        Assert.True(AutomationScheduleCalculator.IsDue(Interval(6), null, now, null, Berlin));
    }

    [Fact]
    public void An_interval_is_due_after_its_hours_and_not_before()
    {
        var last = At(2026, 12, 7, 8, 0);

        Assert.False(AutomationScheduleCalculator.IsDue(Interval(6), last, At(2026, 12, 7, 13, 59), null, Berlin));
        Assert.Equal(last.AddHours(6), AutomationScheduleCalculator.NextDue(Interval(6), last, At(2026, 12, 7, 9, 0), null, Berlin));
        Assert.True(AutomationScheduleCalculator.IsDue(Interval(6), last, At(2026, 12, 7, 14, 0), null, Berlin));
    }

    [Fact]
    public void A_clock_moved_back_past_the_last_run_counts_as_due()
    {
        var now = At(2026, 12, 7, 9, 0);

        Assert.True(AutomationScheduleCalculator.IsDue(Interval(24), now.AddHours(30), now, null, Berlin));
    }

    [Fact]
    public void Daily_is_not_due_before_todays_slot_when_yesterdays_ran()
    {
        var last = At(2026, 12, 6, 8, 5);
        var now = At(2026, 12, 7, 7, 0);

        Assert.False(AutomationScheduleCalculator.IsDue(Daily("08:00"), last, now, null, Berlin));
        Assert.Equal(At(2026, 12, 7, 8, 0), AutomationScheduleCalculator.NextDue(Daily("08:00"), last, now, null, Berlin));
    }

    [Fact]
    public void Daily_is_due_after_todays_slot_and_then_waits_for_tomorrow()
    {
        var last = At(2026, 12, 6, 8, 5);
        var now = At(2026, 12, 7, 9, 0);

        Assert.True(AutomationScheduleCalculator.IsDue(Daily("08:00"), last, now, null, Berlin));

        var ran = At(2026, 12, 7, 9, 0);
        Assert.False(AutomationScheduleCalculator.IsDue(Daily("08:00"), ran, now.AddMinutes(1), null, Berlin));
        Assert.Equal(At(2026, 12, 8, 8, 0), AutomationScheduleCalculator.NextDue(Daily("08:00"), ran, now.AddMinutes(1), null, Berlin));
    }

    [Fact]
    public void Daily_missed_for_three_days_is_due_once_not_three_times()
    {
        var last = At(2026, 12, 3, 8, 5);
        var now = At(2026, 12, 7, 9, 0);

        Assert.Equal(At(2026, 12, 7, 8, 0), AutomationScheduleCalculator.NextDue(Daily("08:00"), last, now, null, Berlin));

        // After that one catch-up run the next slot is tomorrow's, not yesterday's.
        Assert.False(AutomationScheduleCalculator.IsDue(Daily("08:00"), now, now.AddMinutes(1), null, Berlin));
    }

    [Fact]
    public void Weekly_waits_for_the_next_week_after_a_run()
    {
        // 2026-12-07 is a Monday.
        var last = At(2026, 12, 7, 8, 30);
        var now = At(2026, 12, 9, 12, 0);

        var schedule = Weekly(DayOfWeek.Monday, "08:00");
        Assert.False(AutomationScheduleCalculator.IsDue(schedule, last, now, null, Berlin));
        Assert.Equal(At(2026, 12, 14, 8, 0), AutomationScheduleCalculator.NextDue(schedule, last, now, null, Berlin));
        Assert.True(AutomationScheduleCalculator.IsDue(schedule, last, At(2026, 12, 14, 8, 0), null, Berlin));
    }

    [Fact]
    public void Weekly_catches_up_a_missed_week_once()
    {
        var last = At(2026, 11, 23, 8, 30);
        var now = At(2026, 12, 9, 12, 0);

        Assert.Equal(At(2026, 12, 7, 8, 0), AutomationScheduleCalculator.NextDue(Weekly(DayOfWeek.Monday, "08:00"), last, now, null, Berlin));
    }

    [Fact]
    public void AtLogon_waits_for_its_delay_and_runs_once_per_logon()
    {
        var schedule = new AutomationSchedule { Kind = ScheduleKind.AtLogon, LogonDelayMinutes = 10 };
        var logon = At(2026, 12, 7, 10, 0);

        Assert.False(AutomationScheduleCalculator.IsDue(schedule, null, logon.AddMinutes(5), logon, Berlin));
        Assert.Equal(logon.AddMinutes(10), AutomationScheduleCalculator.NextDue(schedule, null, logon.AddMinutes(5), logon, Berlin));
        Assert.True(AutomationScheduleCalculator.IsDue(schedule, null, logon.AddMinutes(11), logon, Berlin));
        Assert.True(AutomationScheduleCalculator.IsDue(schedule, logon.AddDays(-1), logon.AddMinutes(11), logon, Berlin));

        // Ran after this logon: used up until the next one.
        Assert.False(AutomationScheduleCalculator.IsDue(schedule, logon.AddMinutes(12), logon.AddMinutes(30), logon, Berlin));
        Assert.Null(AutomationScheduleCalculator.NextDue(schedule, logon.AddMinutes(12), logon.AddMinutes(30), logon, Berlin));
    }

    [Fact]
    public void AtLogon_without_a_known_logon_time_is_never_due()
    {
        var schedule = new AutomationSchedule { Kind = ScheduleKind.AtLogon };

        Assert.Null(AutomationScheduleCalculator.NextDue(schedule, null, At(2026, 12, 7, 10, 0), null, Berlin));
    }

    [Fact]
    public void A_slot_inside_the_spring_gap_moves_to_the_first_valid_minute()
    {
        // 2026-03-29: clocks go from 02:00 to 03:00, so 02:30 does not exist.
        var last = At(2026, 3, 28, 3, 0);
        var before = At(2026, 3, 29, 1, 59);
        var after = At(2026, 3, 29, 3, 5);

        Assert.False(AutomationScheduleCalculator.IsDue(Daily("02:30"), last, before, null, Berlin));
        Assert.Equal(At(2026, 3, 29, 3, 0), AutomationScheduleCalculator.NextDue(Daily("02:30"), last, before, null, Berlin));
        Assert.True(AutomationScheduleCalculator.IsDue(Daily("02:30"), last, after, null, Berlin));
    }

    [Fact]
    public void An_ambiguous_autumn_slot_runs_once()
    {
        // 2026-10-25: clocks go from 03:00 back to 02:00, so 02:30 happens twice.
        var last = At(2026, 10, 24, 3, 0);
        var firstOccurrence = new DateTimeOffset(2026, 10, 25, 2, 45, 0, TimeSpan.FromHours(2));
        var secondOccurrence = new DateTimeOffset(2026, 10, 25, 2, 45, 0, TimeSpan.FromHours(1));

        Assert.True(AutomationScheduleCalculator.IsDue(Daily("02:30"), last, firstOccurrence, null, Berlin));

        // Ran during the first pass: the repeated hour must not run it again.
        Assert.False(AutomationScheduleCalculator.IsDue(Daily("02:30"), firstOccurrence, secondOccurrence, null, Berlin));
        Assert.Equal(At(2026, 10, 26, 2, 30), AutomationScheduleCalculator.NextDue(Daily("02:30"), firstOccurrence, secondOccurrence, null, Berlin));
    }
}
