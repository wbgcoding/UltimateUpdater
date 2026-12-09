using System.Windows;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater;

// Keeps the autostart entries marked "always keep off" switched off (Services/Startup/StartupGuard.cs).
public partial class App : Application
{
    internal const string StartupGuardJobId = "startup-guard";

    /// <summary>The sign-in run: the same schedule the Task Scheduler task carries (1 minute after sign-in).</summary>
    private static readonly AutomationSchedule StartupGuardSchedule = new() { Kind = ScheduleKind.AtLogon, LogonDelayMinutes = 1 };

    /// <summary>Switches the pinned entries off once, now. Safe for any caller: a pass never throws.</summary>
    private static int RunStartupGuard(SettingsService settings, LoggingService logging, AutomationStateStore state)
    {
        try
        {
            var pins = settings.Current.StartupManager.Pins.ToList();
            if (pins.Count == 0)
                return 0;

            var guard = new StartupGuard(
                logging, state, new StartupAppReader(logging), new StartupChanger(logging, settings.Current.RegistryCleanup));
            return guard.Enforce(pins);
        }
        catch (Exception ex)
        {
            logging.Error("The startup guard failed", ex);
            return 0;
        }
    }

    /// <summary>
    /// At every start, on a background thread so the window never waits for it. Not in an unattended run (a build or a
    /// test must not touch the account's autostart). The elevated worker never runs it.
    /// </summary>
    private void StartStartupGuard(SettingsService settings, LoggingService logging)
    {
        if (IsUnattended || settings.Current.StartupManager.Pins.Count == 0)
            return;

        var state = new AutomationStateStore(logging);
        _ = Background.Run(
            Task.Run(() => RunStartupGuard(settings, logging, state)), logging, "startup guard");
    }

    /// <summary>The scheduler job of the sign-in run (and of a tray app's own scheduler); only while something is pinned.</summary>
    private static IAutomationJob? StartupGuardJob(SettingsService settings, LoggingService logging)
    {
        if (settings.Current.StartupManager.Pins.Count == 0)
            return null;

        return new DelegateAutomationJob(StartupGuardJobId, StartupGuardSchedule, token =>
            Task.Run(
                () =>
                {
                    RunStartupGuard(settings, logging, new AutomationStateStore(logging));
                    return true;
                },
                token));
    }
}
