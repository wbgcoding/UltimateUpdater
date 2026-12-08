using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>What a start with <c>--service</c> on its command line turns into.</summary>
internal enum ServiceStartDecision
{
    /// <summary>No <c>--service</c> anywhere: an ordinary start.</summary>
    NotService,

    /// <summary>The Service Control Manager started this process: host the service.</summary>
    Run,

    /// <summary>The switch is there but the start is not the SCM's: log one line and exit with code 2.</summary>
    Refuse,
}

/// <summary>
/// Decides, before anything touches the data folder or the log, whether this process is the Windows service.
/// Pure so the rule is tested without a service: exactly <c>[--service]</c>, no console or desktop session, and the
/// SYSTEM account. Anything else that mentions the switch is refused, so a user typing it (or a link that smuggles it
/// into a longer command line) never gets a half-service.
/// </summary>
internal static class ServiceArguments
{
    /// <summary>Exit code of a start that carried <c>--service</c> but was not the service control manager.</summary>
    internal const int RefusedExitCode = 2;

    /// <summary>True when any argument is the service switch (any case), so a caller can stay away from user-writable places.</summary>
    internal static bool IsRequested(IEnumerable<string> argumentsWithoutExecutable) =>
        argumentsWithoutExecutable.Any(argument => string.Equals(argument, ElevationService.ServiceArgument, StringComparison.OrdinalIgnoreCase));

    internal static ServiceStartDecision Decide(IReadOnlyList<string> argumentsWithoutExecutable, bool userInteractive, bool isSystem)
    {
        if (!IsRequested(argumentsWithoutExecutable))
            return ServiceStartDecision.NotService;

        var exactlyTheSwitch = argumentsWithoutExecutable.Count == 1
            && string.Equals(argumentsWithoutExecutable[0], ElevationService.ServiceArgument, StringComparison.Ordinal);
        return exactlyTheSwitch && !userInteractive && isSystem ? ServiceStartDecision.Run : ServiceStartDecision.Refuse;
    }
}
