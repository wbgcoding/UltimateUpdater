using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>Who wakes the scheduled runs.</summary>
internal enum BackgroundRoute
{
    /// <summary>The app's Windows service (per-machine installs only).</summary>
    Service,

    /// <summary>One task per job in the Windows Task Scheduler.</summary>
    TaskScheduler,

    /// <summary>Only the running app's own timer; nothing starts it.</summary>
    InProcess,
}

/// <summary>What is known about this install and its settings; the answer follows from these alone.</summary>
internal readonly record struct ServiceFacts(
    bool UseService, bool BackgroundTasks, bool PerMachineInstall, ServiceInfo Service, string? ExePath,
    bool SomethingNeedsTheService);

/// <summary>The route plus whether the service should be set up now (it is missing and a plan needs it).</summary>
internal readonly record struct ServiceAvailability(BackgroundRoute Route, bool ServiceNeeded)
{
    /// <summary>The pure decision. Portable and per-user copies, and a switched-off setting, never use the service.</summary>
    internal static ServiceAvailability Decide(ServiceFacts facts)
    {
        var fallback = facts.BackgroundTasks ? BackgroundRoute.TaskScheduler : BackgroundRoute.InProcess;
        if (!facts.UseService || !facts.PerMachineInstall)
            return new ServiceAvailability(fallback, false);

        switch (facts.Service.Lookup)
        {
            case ServiceLookup.Found:
                return ServiceRegistration.RunsImage(facts.Service.BinaryPath, facts.ExePath)
                    ? new ServiceAvailability(BackgroundRoute.Service, false)
                    : new ServiceAvailability(fallback, false);

            case ServiceLookup.Missing:
                return new ServiceAvailability(fallback, facts.SomethingNeedsTheService);

            default:
                return new ServiceAvailability(fallback, false);
        }
    }

    /// <summary>
    /// A per-machine install: the installer's marker sits beside the exe AND the exe's folder is below the Program
    /// Files known folder. A per-user install (marker, but under the user's profile) and a portable copy are not.
    /// </summary>
    internal static bool IsPerMachineInstall(bool installedMarker, string? exePath, string programFilesRoot) =>
        installedMarker && ServiceRegistration.IsImageInsideProgramFiles(exePath, programFilesRoot);

    /// <summary>True when an enabled plan, custom task timer or the automatic update run is set to run on a schedule.</summary>
    internal static bool SomethingNeedsService(AutomationSettings automation) =>
        (automation.Update.Enabled && automation.Update.Schedule.Kind != ScheduleKind.Off)
        || automation.CleanupPlans.Any(plan => plan.Enabled && plan.Schedule.Kind != ScheduleKind.Off)
        || automation.CustomTaskTimers.Any(timer => timer.Enabled && timer.Schedule.Kind != ScheduleKind.Off);

    /// <summary>Reads this machine (installer marker, the SCM through the unelevated query) and decides.</summary>
    internal static ServiceAvailability Current(AutomationSettings automation, IServiceManager? manager = null)
    {
        var exe = Environment.ProcessPath;
        var perMachine = IsPerMachineInstall(AppPaths.IsInstalled, exe, ProgramFilesPaths.ProgramFiles);

        // Nothing is asked of the Service Control Manager for a copy that can never use the service.
        var info = perMachine && automation.UseService
            ? (manager ?? new ScmServiceManager()).Query(AutomationService.Name)
            : new ServiceInfo(ServiceLookup.Unknown, null);

        return Decide(new ServiceFacts(
            automation.UseService, automation.BackgroundTasks, perMachine, info, exe, SomethingNeedsService(automation)));
    }
}
