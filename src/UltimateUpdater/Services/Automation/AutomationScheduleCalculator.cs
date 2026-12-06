using System.Globalization;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// Pure due-time maths for an <see cref="AutomationSchedule"/>, shared by the scan, the update run, the cleanup plans
/// and the user's own task timers. It never reads the clock or the machine: every input is a parameter, so a test
/// proves the same on every host.
/// </summary>
public static class AutomationScheduleCalculator
{
    private const string FallbackTime = "08:00";

    /// <summary>
    /// When the schedule is next due: a moment at or before <paramref name="now"/> means due now, a later one
    /// means wait, <c>null</c> means never (Off, a sign-in schedule that already ran this sign-in, or no known sign-in).
    /// </summary>
    /// <param name="lastRun">When the job last ran (a manual run counts); null when it never did.</param>
    /// <param name="logonTime">When the user signed in, for <see cref="ScheduleKind.AtLogon"/>.</param>
    /// <param name="zone">Zone that "08:00" refers to; defaults to <see cref="TimeZoneInfo.Local"/>.</param>
    public static DateTimeOffset? NextDue(
        AutomationSchedule schedule, DateTimeOffset? lastRun, DateTimeOffset now, DateTimeOffset? logonTime,
        TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        switch (schedule.Kind)
        {
            case ScheduleKind.Interval:
                return NextInterval(schedule, lastRun, now);
            case ScheduleKind.Daily:
                return NextSlot(schedule, lastRun, now, zone, stepDays: 1);
            case ScheduleKind.Weekly:
                return NextSlot(schedule, lastRun, now, zone, stepDays: 7);
            case ScheduleKind.AtLogon:
                return NextAtLogon(schedule, lastRun, logonTime);
            default:
                return null;
        }
    }

    /// <summary>True when <see cref="NextDue"/> is at or before <paramref name="now"/>.</summary>
    public static bool IsDue(
        AutomationSchedule schedule, DateTimeOffset? lastRun, DateTimeOffset now, DateTimeOffset? logonTime,
        TimeZoneInfo? zone = null) =>
        NextDue(schedule, lastRun, now, logonTime, zone) is { } due && due <= now;

    private static DateTimeOffset NextInterval(AutomationSchedule schedule, DateTimeOffset? lastRun, DateTimeOffset now)
    {
        // Never ran: due. A last run in the future means the clock was moved back (a wrong RTC corrected by
        // time sync): that reads as due too, not as hours or a year of silence until the clock catches up.
        if (lastRun is not { } last || last > now)
            return now;

        return last + TimeSpan.FromHours(Math.Clamp(schedule.IntervalHours, 1, 720));
    }

    private static DateTimeOffset? NextAtLogon(AutomationSchedule schedule, DateTimeOffset? lastRun, DateTimeOffset? logonTime)
    {
        if (logonTime is not { } logon)
            return null;

        // Once per sign-in: a run after the sign-in (even a manual one) uses it up.
        if (lastRun is { } last && last >= logon)
            return null;

        return logon + TimeSpan.FromMinutes(Math.Clamp(schedule.LogonDelayMinutes, 0, 240));
    }

    /// <summary>Daily (step 1) and weekly (step 7). The latest slot at or before now is "the slot that counts": when the
    /// job has not run since it, that slot is due once (a slot missed while the PC was off, however many days, catches
    /// up exactly once); otherwise the next one is a step later.</summary>
    private static DateTimeOffset NextSlot(
        AutomationSchedule schedule, DateTimeOffset? lastRun, DateTimeOffset now, TimeZoneInfo zone, int stepDays)
    {
        var time = ParseTime(schedule.TimeOfDay);
        var date = TimeZoneInfo.ConvertTime(now, zone).Date;
        if (stepDays == 7)
        {
            while (date.DayOfWeek != schedule.Day)
                date = date.AddDays(-1);
        }

        var slot = SlotOn(date, time, zone);
        if (slot > now)
        {
            date = date.AddDays(-stepDays);
            slot = SlotOn(date, time, zone);
        }

        if (lastRun is not { } last || last < slot)
            return slot;

        return SlotOn(date.AddDays(stepDays), time, zone);
    }

    /// <summary>The instant of <paramref name="time"/> on a local calendar day. A time inside the spring gap moves to the
    /// first valid minute after it; an ambiguous autumn time is the first of its two occurrences.</summary>
    internal static DateTimeOffset SlotOn(DateTime date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.Date + time.ToTimeSpan(), DateTimeKind.Unspecified);
        for (var guard = 0; zone.IsInvalidTime(local) && guard < 24 * 60; guard++)
            local = local.AddMinutes(1);

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    private static TimeOnly ParseTime(string? text) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : TimeOnly.ParseExact(FallbackTime, "HH:mm", CultureInfo.InvariantCulture);
}
