using System.Diagnostics;
using System.ServiceProcess;
using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// Entry of a process the Service Control Manager started with <c>--service</c> (decided by
/// <see cref="ServiceArguments.Decide"/> before any other startup code). Runs as SYSTEM, so it reads no settings,
/// opens no window, takes no single-instance lock and never touches <c>AppPaths</c>: its only places are the
/// admin-only folders under ProgramData, each level checked before the first write.
/// </summary>
internal static class ServiceProgram
{
    /// <summary>Exit code when a runtime load variable is set in the service's environment.</summary>
    internal const int EnvironmentRefusedExitCode = 6;

    internal static int Run()
    {
        // The same refusal the elevated worker applies: a variable that names a profiler or hook was already acted on.
        var loadVariables = NativeLoadEnvironment.FindSet();
        if (loadVariables.Count > 0)
        {
            ServiceLog.WriteEvent(
                "The environment of the service sets runtime load variables (" + string.Join(", ", loadVariables)
                + "). The service was not started.",
                EventLogEntryType.Error);
            return EnvironmentRefusedExitCode;
        }

        var folders = ServiceFolders.Default();
        ServiceScheduler? scheduler = null;
        ServiceLog log;

        // Fail closed: one untrusted level (a reparse point, a user-owned folder) and nothing is written anywhere.
        if (folders.EnsureLogs())
        {
            var logging = new LoggingService(folders.Logs);
            logging.CleanupOldLogs(ServiceLog.RetentionDays);
            log = new ServiceLog(logging);
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                log.Error("Unhandled exception", args.ExceptionObject as Exception);
                log.Flush();
            };

            scheduler = new ServiceScheduler(
                new EmptyConfigSource(), new NoSessionLauncher(), new ServiceStateStore(folders, log), log);
        }
        else
        {
            log = ServiceLog.Silent;
            ServiceLog.WriteEvent(
                "A folder of the service is a link or not owned by an administrator. The service stays idle and writes nothing.",
                EventLogEntryType.Warning);
        }

        ServiceBase.Run(new AutomationService(scheduler, log));
        return 0;
    }

    // Stand-ins until the protected config reader and the session launcher exist.
    private sealed class EmptyConfigSource : IServiceConfigSource
    {
        public IReadOnlyList<ServiceUserConfig> LoadAll() => [];
    }

    private sealed class NoSessionLauncher : ISessionLauncher
    {
        public ServiceSession? FindSession(string sid) => null;

        public bool Launch(string sid, string jobId) => false;
    }
}
