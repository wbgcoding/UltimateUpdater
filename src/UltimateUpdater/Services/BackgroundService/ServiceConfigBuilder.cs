using System.Security.Cryptography;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Install;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>Turns the user's automation settings into the config the service may act on. Pure: no machine access.</summary>
internal static class ServiceConfigBuilder
{
    /// <summary>
    /// What the service should know. Nothing at all (an empty config) while background tasks are off. The admin scope
    /// lists only what the user chose to run unattended: the update run in Automatic mode, and the admin rows ticked in
    /// the profile of an Automatic cleanup plan. Own tasks that may run elevated are added by the own-task feature,
    /// each pinned by the hash of its definition; none exist yet.
    /// </summary>
    /// <param name="startupGuard">The startup guard job (a pinned autostart entry exists).</param>
    /// <param name="selectionOf">The ticked row ids of a cleanup profile.</param>
    /// <param name="adminRowIds">The cleanup rows that need administrator rights and may run unattended (<c>CleanupHeadlessRules.UnattendedAdminRowIds</c>); a ticked row outside this set never enters the config.</param>
    /// <param name="ignoredKeys">The package keys the user ignored or snoozed; the ones of admin sources travel in the scope.</param>
    /// <param name="customTaskExists">Whether the own task behind a timer still exists; a timer of a deleted task is left out. Null counts every task as present.</param>
    internal static ServiceConfig Build(
        AutomationSettings automation, bool startupGuard,
        Func<string, IReadOnlySet<string>> selectionOf, IReadOnlySet<string> adminRowIds,
        IEnumerable<string>? ignoredKeys = null, Func<string, bool>? customTaskExists = null)
    {
        var config = new ServiceConfig { StartupDelayMinutes = automation.StartupDelayMinutes };
        if (!automation.BackgroundTasks)
            return config;

        void Add(string jobId, AutomationSchedule schedule, AutomationMode mode)
        {
            if (schedule.Kind == ScheduleKind.Off)
                return;

            config.Jobs.Add(new ServiceJob
            {
                JobId = jobId,
                Schedule = Copy(schedule),
                Mode = mode,
                OnlyOnAc = automation.Conditions.OnlyOnAc,
                RespectMetered = automation.Conditions.RespectMetered,
            });
        }

        Add("scan", automation.ScanSchedule, AutomationMode.Ask);
        if (automation.Update.Enabled)
        {
            Add("update", automation.Update.Schedule, automation.Update.Mode);
            config.AdminScope.Updates = automation.Update.Schedule.Kind != ScheduleKind.Off && automation.Update.Mode == AutomationMode.Automatic;
        }

        if (config.AdminScope.Updates)
        {
            var excluded = (ignoredKeys ?? [])
                .Where(key => key is not null && key.IndexOf(':') is var colon and > 0 && InstallQueue.NeedsElevation(key[..colon]))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

            // A list the config cannot carry whole is no list: the unattended admin updates stay off rather than
            // run without a package the user told us to leave alone.
            if (excluded.Count > ServiceConfigValidator.MaxExcludedKeys || excluded.Any(key => key.Length > ServiceConfigValidator.MaxExcludedKeyLength))
                config.AdminScope.Updates = false;
            else
                config.AdminScope.ExcludedKeys = excluded;
        }

        var rows = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var plan in automation.CleanupPlans.Where(plan => plan.Enabled))
        {
            Add("cleanup-" + plan.Id, plan.Schedule, plan.Mode);
            if (plan.Schedule.Kind != ScheduleKind.Off && plan.Mode == AutomationMode.Automatic)
                rows.UnionWith(selectionOf(plan.ProfileId).Where(adminRowIds.Contains));
        }

        config.AdminScope.CleanupRowIds = [.. rows];

        foreach (var timer in automation.CustomTaskTimers.Where(timer => timer.Enabled && (customTaskExists?.Invoke(timer.TaskId) ?? true)))
            Add("task-" + timer.TaskId, timer.Schedule, timer.Mode);

        if (startupGuard)
            Add("startup-guard", new AutomationSchedule { Kind = ScheduleKind.AtLogon, LogonDelayMinutes = 1 }, AutomationMode.Ask);

        return config;
    }

    /// <summary>SHA-256 (lowercase hex) of the config as it is written; equal hashes mean nothing to push.</summary>
    internal static string Hash(ServiceConfig config) =>
        Convert.ToHexStringLower(SHA256.HashData(ServiceConfigValidator.Serialize(config)));

    private static AutomationSchedule Copy(AutomationSchedule schedule) => new()
    {
        Kind = schedule.Kind,
        IntervalHours = schedule.IntervalHours,
        TimeOfDay = schedule.TimeOfDay,
        Day = schedule.Day,
        LogonDelayMinutes = schedule.LogonDelayMinutes,
    };
}
