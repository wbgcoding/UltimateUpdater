using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The "service-config" job inside the elevated worker. The payload is the config object and nothing else: the
/// account it is stored for is the SID of this worker's own token, never a field of the job, so one account can
/// never write another account's file. A valid empty config removes the account's file.
/// </summary>
internal static class ServiceConfigWorker
{
    /// <param name="folders">Test seam; the real ProgramData folders by default.</param>
    /// <param name="ownSid">Test seam; the SID of the worker's own token by default.</param>
    /// <param name="adminRowIds">Test seam; the catalogue's admin rows by default.</param>
    internal static void RunJob(
        JsonElement payload, StreamWriter writer, string jobId, LoggingService logging,
        ServiceFolders? folders = null, string? ownSid = null, Func<IReadOnlySet<string>>? adminRowIds = null)
    {
        var ok = TryApply(payload, logging, folders ?? ServiceFolders.Default(), ownSid ?? OwnSid(), adminRowIds, out var error);
        if (!ok)
            logging.Warn($"Elevated job '{ServiceWorker.ConfigKind}' refused or failed: {error}");

        // Before the result: the app stops reading at the job's "done", and this is where a refusal's reason reaches its log.
        ElevatedWorker.DrainLog(writer, jobId, line => new InstallProgressMessage { Type = "log", Status = line });
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage
        {
            Type = "result", SourceId = "service", Success = ok, Error = ok ? null : error,
        });
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
    }

    internal static bool TryApply(
        JsonElement payload, LoggingService logging, ServiceFolders folders, string? sid,
        Func<IReadOnlySet<string>>? adminRowIds, out string? error)
    {
        error = null;
        if (payload.ValueKind != JsonValueKind.Object)
        {
            error = "the job carries no config object";
            return false;
        }

        var raw = payload.GetRawText();
        if (Encoding.UTF8.GetByteCount(raw) > ServiceConfig.MaxBytes)
        {
            error = "the config is larger than allowed";
            return false;
        }

        var config = ServiceConfigValidator.Parse(Encoding.UTF8.GetBytes(raw));
        var rows = adminRowIds ?? ServiceConfigStore.DefaultAdminRows;
        string? invalid = null;
        if (config is null || !ServiceConfigValidator.TryValidate(config, rows, out invalid))
        {
            error = invalid ?? "the config is not of the expected shape";
            return false;
        }

        if (sid is null || !ServiceConfigStore.IsSid(sid))
        {
            error = "the account of this worker is unknown";
            return false;
        }

        var store = new ServiceConfigStore(folders, new ServiceLog(logging), rows);
        return ServiceConfigValidator.IsEmpty(config) ? store.Delete(sid, out error) : store.Write(sid, config, out error);
    }

    /// <summary>The account this worker runs as: its own token, the only place the SID may come from.</summary>
    private static string? OwnSid() => WindowsIdentity.GetCurrent().User?.Value;
}
