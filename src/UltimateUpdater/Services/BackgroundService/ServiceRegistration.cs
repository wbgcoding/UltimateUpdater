using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.BackgroundService;

internal enum ServiceLookup
{
    /// <summary>The Service Control Manager could not be asked (or refused the question).</summary>
    Unknown,

    Missing,
    Found,
}

/// <summary>What the Service Control Manager says about one service.</summary>
internal readonly record struct ServiceInfo(ServiceLookup Lookup, string? BinaryPath);

/// <summary>Everything the service is created with. Built only by <see cref="ServiceRegistration.Define"/>.</summary>
internal sealed record ServiceDefinition(
    string Name, string DisplayName, string Description, string BinaryPath, IReadOnlyList<string> RequiredPrivileges);

/// <summary>The few Service Control Manager calls the setup needs; a fake stands in for tests.</summary>
internal interface IServiceManager
{
    ServiceInfo Query(string name);

    /// <summary>Creates the service, or brings an existing one to the same definition.</summary>
    bool CreateOrReconfigure(ServiceDefinition definition, out string? error);

    bool Start(string name, out string? error);

    /// <summary>Stops (waiting up to <paramref name="stopWait"/>) and deletes; a service that is not there counts as done.</summary>
    bool StopAndDelete(string name, TimeSpan stopWait, out string? error);
}

/// <summary>
/// Setting up and taking down the one Windows service of the installed app. Nothing in a job names the service,
/// its path or its arguments: the name is a constant, the image is the running exe (pinned and trust-checked by
/// the caller), the arguments are the fixed <c>--service</c>.
/// </summary>
internal static class ServiceRegistration
{
    internal const string DisplayName = "Ultimate Updater Background Service";
    internal const string Description = "Runs scheduled updates and cleanups of Ultimate Updater.";

    internal static readonly TimeSpan StopWait = TimeSpan.FromSeconds(20);

    /// <summary>The service needs these and nothing else: to find a session's token and start a process in it, to
    /// answer on the control pipe, and to walk folders.</summary>
    internal static readonly string[] RequiredPrivileges =
    [
        "SeTcbPrivilege", "SeAssignPrimaryTokenPrivilege", "SeIncreaseQuotaPrivilege", "SeImpersonatePrivilege",
        "SeChangeNotifyPrivilege",
    ];

    /// <summary>The quoted image followed by the one argument the service host accepts.</summary>
    internal static string BuildBinaryPath(string image) => $"\"{image}\" {ElevationService.ServiceArgument}";

    internal static ServiceDefinition Define(string image) =>
        new(AutomationService.Name, DisplayName, Description, BuildBinaryPath(image), RequiredPrivileges);

    /// <summary>
    /// An empty JSON object, nothing else. A job that carries a path, a name or an argument (or anything at all) is
    /// refused rather than having the extra ignored: the fields it could carry are the ones an attacker would use.
    /// </summary>
    internal static bool IsEmptyPayload(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && !payload.EnumerateObject().Any();

    /// <summary>
    /// True when <paramref name="image"/> is a file inside <paramref name="programFilesRoot"/> (a real descendant,
    /// compared by whole path segments, no <c>..</c>). Only what an administrator installed may run as SYSTEM.
    /// </summary>
    internal static bool IsImageInsideProgramFiles(string? image, string? programFilesRoot)
    {
        if (string.IsNullOrWhiteSpace(image) || string.IsNullOrWhiteSpace(programFilesRoot)
            || !Path.IsPathFullyQualified(image) || !Path.IsPathFullyQualified(programFilesRoot)
            || image.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var root = Path.GetFullPath(programFilesRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(image).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when a service with this binary path runs <paramref name="exe"/> as the service host.</summary>
    internal static bool RunsImage(string? binaryPath, string? exe) =>
        !string.IsNullOrWhiteSpace(binaryPath) && !string.IsNullOrWhiteSpace(exe)
        && string.Equals(binaryPath.Trim(), BuildBinaryPath(exe), StringComparison.OrdinalIgnoreCase);

    /// <summary>Creates (or repairs) the service for <paramref name="image"/> and starts it.</summary>
    internal static bool Install(IServiceManager manager, string image, LoggingService logging, out string? error)
    {
        if (!manager.CreateOrReconfigure(Define(image), out error))
        {
            logging.Warn($"Service setup failed: {error}");
            return false;
        }

        if (!manager.Start(AutomationService.Name, out error))
        {
            logging.Warn($"Service start failed: {error}");
            return false;
        }

        logging.Info("The background service is set up and running.");
        return true;
    }

    /// <summary>Stops and deletes <see cref="AutomationService.Name"/>, and no other service.</summary>
    internal static bool Remove(IServiceManager manager, LoggingService logging, out string? error)
    {
        if (!manager.StopAndDelete(AutomationService.Name, StopWait, out error))
        {
            logging.Warn($"Service removal failed: {error}");
            return false;
        }

        logging.Info("The background service was removed.");
        return true;
    }
}
