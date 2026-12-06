using System.IO;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Platform;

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

            return ServiceRegistration.Install(manager, image, logging, out error);
        }
    }
}
