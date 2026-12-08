using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater;

// The Windows service branch: decided before the log, the crash handlers or any data folder exists.
public partial class App : Application
{
    /// <summary>
    /// Handles a start that names <c>--service</c>. Returns true when the process is done deciding (it either hosts
    /// the service or refuses), so <c>OnStartup</c> returns without doing anything else; false is an ordinary start.
    /// As SYSTEM this must not touch <c>AppPaths</c> (it would land in the SYSTEM profile), the user's settings or
    /// the temp folder, hence it runs before <c>new LoggingService()</c> and the crash handlers.
    /// </summary>
    private async Task<bool> TryRunAsServiceAsync(string[] args)
    {
        bool isSystem;
        using (var identity = WindowsIdentity.GetCurrent())
            isSystem = identity.IsSystem;

        switch (ServiceArguments.Decide(args, Environment.UserInteractive, isSystem))
        {
            case ServiceStartDecision.NotService:
                return false;

            case ServiceStartDecision.Refuse:
                ServiceLog.WriteEvent(
                    "The service switch was refused: it is accepted only as the single argument of a service start.",
                    EventLogEntryType.Warning);
                Shutdown(ServiceArguments.RefusedExitCode);
                return true;

            default:
                // ServiceBase.Run blocks until the service stops; keep the dispatcher free meanwhile.
                var exitCode = await Task.Run(ServiceProgram.Run);
                Shutdown(exitCode);
                return true;
        }
    }
}
