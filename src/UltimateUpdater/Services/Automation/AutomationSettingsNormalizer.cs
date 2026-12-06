using System.Globalization;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// Puts the automation and startup-manager sections of a loaded settings.json into range: a hand-edited or
/// out-of-range value must never reach the scheduler or the elevated worker unchecked. Also carries the
/// schema 2 to 3 move of the scan interval, AC and metered switches. Pure; <c>SettingsService.Normalize</c> calls it.
/// </summary>
internal static class AutomationSettingsNormalizer
{
    internal const int MaxCleanupPlans = 10;
    internal const int MaxCustomTaskTimers = 20;
    internal const int MaxPins = 100;
    internal const int MaxKeys = 500;
    internal const int MaxStringLength = 300;

    internal static readonly int[] StartupDelayChoices = [0, 2, 5, 10, 30];
    private static readonly string[] StartupTabs = ["apps", "services", "tasks"];

    /// <summary>Schema 2 to 3: the legacy scan fields become the scan schedule and the conditions, then are cleared.
    /// With <paramref name="apply"/> false (a file already at version 3) the leftovers are only cleared.</summary>
    internal static void MigrateLegacyScanFields(AppSettings settings, bool apply)
    {
        var scan = settings.Scan;
        var automation = settings.Automation;

        if (apply && scan.LegacyIntervalMinutes is { } minutes)
        {
            automation.ScanSchedule = minutes <= 0
                ? new AutomationSchedule { Kind = ScheduleKind.Off }
                : new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = Math.Max(1, minutes / 60) };
        }

        if (apply && scan.LegacyOnlyOnAc is { } onlyOnAc)
            automation.Conditions.OnlyOnAc = onlyOnAc;
        if (apply && scan.LegacyRespectMetered is { } respectMetered)
            automation.Conditions.RespectMetered = respectMetered;

        scan.LegacyIntervalMinutes = null;
        scan.LegacyOnlyOnAc = null;
        scan.LegacyRespectMetered = null;
    }

    internal static void Normalize(AppSettings settings)
    {
        settings.Automation ??= new AutomationSettings();
        settings.StartupManager ??= new StartupManagerSettings();
        NormalizeAutomation(settings.Automation);
        NormalizeStartupManager(settings.StartupManager);
    }

    private static void NormalizeAutomation(AutomationSettings automation)
    {
        automation.Conditions ??= new AutomationConditions();
        automation.ScanSchedule = NormalizeSchedule(automation.ScanSchedule, new AutomationSchedule { Kind = ScheduleKind.Interval });
        automation.StartupDelayMinutes = NearestStartupDelay(automation.StartupDelayMinutes);
        if (automation.ServiceConfigHash is { Length: > MaxStringLength })
            automation.ServiceConfigHash = null;

        automation.Update ??= new AutoUpdateSettings();
        var update = automation.Update;
        update.Schedule = NormalizeSchedule(update.Schedule, new AutomationSchedule { Kind = ScheduleKind.Daily, TimeOfDay = "12:00" });
        update.Mode = Defined(update.Mode, AutomationMode.Ask);
        update.ListedKeys = CleanList(update.ListedKeys, MaxKeys);
        update.ExcludedKeys = CleanList(update.ExcludedKeys, MaxKeys);
        update.SourceIds = CleanList(update.SourceIds, MaxKeys);

        automation.CleanupPlans ??= [];
        automation.CleanupPlans.RemoveAll(plan => plan is null);
        if (automation.CleanupPlans.Count > MaxCleanupPlans)
            automation.CleanupPlans.RemoveRange(MaxCleanupPlans, automation.CleanupPlans.Count - MaxCleanupPlans);
        foreach (var plan in automation.CleanupPlans)
        {
            if (string.IsNullOrWhiteSpace(plan.Id) || plan.Id.Length > MaxStringLength)
                plan.Id = Guid.NewGuid().ToString("N");
            plan.ProfileId = Cap(plan.ProfileId);
            plan.Mode = Defined(plan.Mode, AutomationMode.Ask);
            plan.Schedule = NormalizeSchedule(plan.Schedule, new AutomationSchedule
            {
                Kind = ScheduleKind.Weekly,
                Day = DayOfWeek.Sunday,
                TimeOfDay = "10:00",
            });
        }

        automation.CustomTaskTimers ??= [];
        automation.CustomTaskTimers.RemoveAll(timer => timer is null);
        if (automation.CustomTaskTimers.Count > MaxCustomTaskTimers)
            automation.CustomTaskTimers.RemoveRange(MaxCustomTaskTimers, automation.CustomTaskTimers.Count - MaxCustomTaskTimers);
        foreach (var timer in automation.CustomTaskTimers)
        {
            timer.TaskId = Cap(timer.TaskId);
            timer.Mode = Defined(timer.Mode, AutomationMode.Ask);
            timer.Schedule = NormalizeSchedule(timer.Schedule, new AutomationSchedule());
        }
    }

    private static void NormalizeStartupManager(StartupManagerSettings manager)
    {
        if (manager.LastTab is null || !StartupTabs.Contains(manager.LastTab))
            manager.LastTab = "apps";

        manager.Pins ??= [];
        manager.Pins.RemoveAll(pin => pin is null || string.IsNullOrWhiteSpace(pin.Location) || string.IsNullOrWhiteSpace(pin.Name));
        if (manager.Pins.Count > MaxPins)
            manager.Pins.RemoveRange(MaxPins, manager.Pins.Count - MaxPins);
        foreach (var pin in manager.Pins)
        {
            pin.Location = Cap(pin.Location);
            pin.Name = Cap(pin.Name);
            if (pin.ExecutableFileName is { } exe)
                pin.ExecutableFileName = Cap(exe);
        }
    }

    internal static AutomationSchedule NormalizeSchedule(AutomationSchedule? schedule, AutomationSchedule fallback)
    {
        schedule ??= fallback;
        schedule.Kind = Defined(schedule.Kind, fallback.Kind);
        schedule.Day = Defined(schedule.Day, fallback.Day);
        schedule.IntervalHours = Math.Clamp(schedule.IntervalHours, 1, 720);
        schedule.LogonDelayMinutes = Math.Clamp(schedule.LogonDelayMinutes, 0, 240);
        if (schedule.TimeOfDay is null
            || !TimeOnly.TryParseExact(schedule.TimeOfDay, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            schedule.TimeOfDay = "08:00";
        }

        return schedule;
    }

    internal static int NearestStartupDelay(int minutes) =>
        StartupDelayChoices.OrderBy(choice => Math.Abs(choice - minutes)).First();

    private static T Defined<T>(T value, T fallback) where T : struct, Enum =>
        Enum.IsDefined(value) ? value : fallback;

    private static string Cap(string? text) =>
        text is null ? "" : text.Length > MaxStringLength ? text[..MaxStringLength] : text;

    /// <summary>Non-null, no blank entries, each capped, de-duplicated ignoring case, at most <paramref name="max"/> kept.</summary>
    private static List<string> CleanList(List<string>? list, int max)
    {
        if (list is null)
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in list)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var entry = Cap(raw);
            if (seen.Add(entry))
                result.Add(entry);
            if (result.Count >= max)
                break;
        }

        return result;
    }
}
