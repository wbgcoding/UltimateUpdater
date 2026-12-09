using System.IO;
using System.Security.Principal;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// The "autostart-impact" job inside the elevated worker: reads the startup measurement files of the worker's own
/// account and the last boot duration, and sends them back as one result. Read-only (no file, no registry value, no
/// process), so it is not exclusive and takes no lane. The payload must be an empty object: nothing from the pipe
/// reaches the read, the folder is the fixed Windows one and the account is the worker's own token user.
/// </summary>
internal static class StartupImpactWorker
{
    internal const string JobKind = "autostart-impact";

    /// <summary>The Error text of a refused or failed read; a resx key, the reason travels in Detail.</summary>
    internal const string FailedKey = StartupWorker.FailedKey;

    /// <summary>Test seam: replaces the real read, given the account's SID.</summary>
    internal static readonly AsyncLocal<Func<string, StartupImpactSnapshot?>?> ReadForTest = new();

    /// <summary>The Detail of a read refused because the worker runs as another account than the app.</summary>
    internal const string OtherAccountDetail = "other-account";

    /// <summary>Test seam: replaces the read of the app's account SID.</summary>
    internal static readonly AsyncLocal<Func<string?>?> ServerSidForTest = new();

    /// <summary>True for an object without a single property, the only payload this job accepts.</summary>
    internal static bool IsEmptyObject(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && !payload.EnumerateObject().Any();

    public static async Task RunJobAsync(
        JsonElement payload, StreamWriter writer, string jobId, LoggingService logging, CancellationToken cancellationToken)
    {
        if (!IsEmptyObject(payload))
        {
            logging.Warn("Startup impact read refused: the payload is not an empty object.");
            Send(writer, jobId, null, "payload-not-empty");
            return;
        }

        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid is null)
        {
            Send(writer, jobId, null, "no-account");
            return;
        }

        // Over-the-shoulder elevation runs this worker as the administrator account whose files are not the asking
        // user's: answering would hand one account's measured program paths to another. Only an equal SID reads.
        var serverSid = (ServerSidForTest.Value ?? PipePeer.ServerSid)();
        if (!string.Equals(serverSid, sid, StringComparison.OrdinalIgnoreCase))
        {
            logging.Warn("Startup impact read refused: the worker runs as another account than the app.");
            Send(writer, jobId, null, OtherAccountDetail);
            return;
        }

        StartupImpactSnapshot? snapshot;
        try
        {
            var read = ReadForTest.Value ?? StartupImpactReader.ReadFor;
            snapshot = await Task.Run(() => read(sid), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or System.ComponentModel.Win32Exception)
        {
            logging.Warn($"Startup impact read failed: {ex.GetType().Name}.");
            Send(writer, jobId, null, ex.GetType().Name);
            return;
        }

        logging.Info($"Startup impact read: {snapshot?.Items.Count ?? 0} programs.");
        Send(writer, jobId, snapshot, snapshot is null ? "unreadable" : null);
    }

    private static void Send(StreamWriter writer, string jobId, StartupImpactSnapshot? snapshot, string? failure)
    {
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage
        {
            Type = "result",
            SourceId = StartupWorker.SourceId,
            ItemId = "impact",
            Success = failure is null,
            Error = failure is null ? null : FailedKey,
            Detail = failure,
            StartupImpact = snapshot,
        });
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
    }
}
