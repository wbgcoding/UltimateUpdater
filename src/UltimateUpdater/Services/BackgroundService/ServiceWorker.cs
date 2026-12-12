using System.IO;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The "service-install" and "service-remove" jobs inside the elevated worker (and the hand-off of "service-config" to
/// <see cref="ServiceConfigWorker"/>). Install and remove carry an empty payload: the
/// service name, its image and its arguments are never taken from the app's side of the pipe. Install pins the
/// worker's own exe, requires a trusted location under Program Files, and only then creates the service.
/// </summary>
internal static class ServiceWorker
{
    internal const string InstallKind = "service-install";
    internal const string RemoveKind = "service-remove";
    internal const string ConfigKind = "service-config";

    /// <summary>The error text of a refused install whose ProgramData folder was made by someone else; the app
    /// side matches it to show its own message.</summary>
    internal const string UntrustedRootError = "untrusted-program-data-root";

    internal static bool IsServiceKind(string kind) => kind is InstallKind or RemoveKind or ConfigKind;

    /// <param name="manager">Test seam; the real Service Control Manager by default.</param>
    /// <param name="programFilesRoot">Test seam; the Program Files known folder by default.</param>
    internal static Task RunJobAsync(
        string kind, JsonElement payload, StreamWriter writer, string jobId, LoggingService logging,
        IServiceManager? manager = null, string? programFilesRoot = null) => Task.Run(() =>
    {
        if (kind == ConfigKind)
        {
            ServiceConfigWorker.RunJob(payload, writer, jobId, logging);
            return;
        }

        manager ??= new ScmServiceManager();
        string? error;
        bool ok;

        if (!ServiceRegistration.IsEmptyPayload(payload))
        {
            error = "the job carries fields it must not have";
            ok = false;
        }
        else if (kind == RemoveKind)
        {
            ok = ServiceRegistration.Remove(manager, logging, out error);
        }
        else
        {
            ok = TryInstall(manager, logging, programFilesRoot ?? ProgramFilesPaths.ProgramFiles, out error);
        }

        if (!ok)
            logging.Warn($"Elevated job '{kind}' refused or failed: {error}");

        ElevatedWorker.DrainLog(writer, jobId, line => new InstallProgressMessage { Type = "log", Status = line });
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage
        {
            Type = "result", SourceId = "service", Success = ok, Error = ok ? null : error,
        });
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
    });

    private static bool TryInstall(IServiceManager manager, LoggingService logging, string programFiles, out string? error)
    {
        var image = Environment.ProcessPath;
        if (string.IsNullOrEmpty(image))
        {
            error = "the path of the running app is unknown";
            return false;
        }

        // The pin is held until the service is created: the file and its folders cannot be swapped between the
        // trust check and the moment Windows records the path.
        FileStream pin;
        try
        {
            pin = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "the app's own file could not be pinned";
            return false;
        }

        using (pin)
        {
            if (!ElevatedPathTrust.IsTrustedLocation(image, pin))
            {
                error = "the app is not in a location only administrators can change";
                return false;
            }

            if (!ServiceRegistration.IsImageInsideProgramFiles(image, programFiles))
            {
                error = "the app is not installed under Program Files";
                return false;
            }

            if (!ProgramDataRootIsUsable(ServiceFolders.Default()))
            {
                error = UntrustedRootError;
                return false;
            }

            return ServiceRegistration.Install(manager, image, logging, out error);
        }
    }

    /// <summary>
    /// False when <c>%ProgramData%\UltimateUpdater</c> or its <c>service</c> folder already exists but is not what
    /// the service would trust: a reparse point (checked first), a folder owned by an ordinary account, or one other
    /// accounts may change. The service would refuse such a level for good and sit idle, so the install says so now.
    /// A missing level is fine, the service makes it itself. Nothing is taken over or reset here: a folder a user
    /// made may hold what that user can still swap.
    /// </summary>
    internal static bool ProgramDataRootIsUsable(ServiceFolders folders)
    {
        foreach (var level in folders.RootLevels)
        {
            if (!DriverBackupStaging.PathExists(level))
                return true;

            if (!AdminOnlyDirectory.IsTrustedExisting(level))
                return false;
        }

        return true;
    }
}
