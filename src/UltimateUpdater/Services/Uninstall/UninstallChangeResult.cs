namespace UltimateUpdater.Services.Uninstall;

/// <summary>What the start of a change or repair program came to: whether it started, and its exit code when the wait saw it end.</summary>
internal readonly record struct UninstallChangeResult(bool Started, int? ExitCode = null)
{
    /// <summary>Windows Installer: the action finished and needs a restart (ERROR_SUCCESS_REBOOT_REQUIRED).</summary>
    internal const int RestartRequiredExitCode = 3010;

    /// <summary>Windows Installer: the action finished and started a restart itself (ERROR_SUCCESS_REBOOT_INITIATED).</summary>
    internal const int RestartInitiatedExitCode = 1641;

    internal static UninstallChangeResult NotStarted => new(false);

    internal static UninstallChangeResult Ran(int? exitCode = null) => new(true, exitCode);

    /// <summary>True when the program ended with a code that says the PC must be restarted to finish the job.</summary>
    internal bool NeedsRestart => ExitCode is RestartRequiredExitCode or RestartInitiatedExitCode;
}
