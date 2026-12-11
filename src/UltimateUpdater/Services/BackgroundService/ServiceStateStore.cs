using System.IO;
using System.Text;
using System.Text.Json;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>When the service last woke each job of each account. Memory first; the file only survives a restart.</summary>
internal sealed class ServiceState
{
    /// <summary>Account SID, then job id, then the time the service last started that job.</summary>
    public Dictionary<string, Dictionary<string, DateTimeOffset>> LastWake { get; set; } = [];

    /// <summary>Account SID, then job id, then how many times the service started that job for its current slot (1 = the first start).</summary>
    public Dictionary<string, Dictionary<string, int>> Attempts { get; set; } = [];
}

internal interface IServiceStateStore
{
    ServiceState Load();

    /// <summary>True when the state is on disk; false when nothing was written (no trusted folder, too large, failed).</summary>
    bool Save(ServiceState state);
}

/// <summary>
/// <c>%ProgramData%\UltimateUpdater\service\state.json</c>: written only by the service, at most 64 KB, in a folder
/// only administrators can change. A file that is missing, too large or unreadable counts as no state.
/// </summary>
internal sealed class ServiceStateStore(ServiceFolders folders, ServiceLog log) : IServiceStateStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public ServiceState Load()
    {
        try
        {
            var info = new FileInfo(folders.StatePath);
            if (!info.Exists || info.Length > ServiceFolders.MaxStateBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return new ServiceState();

            return JsonSerializer.Deserialize<ServiceState>(File.ReadAllText(folders.StatePath, Encoding.UTF8), Json) ?? new ServiceState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            log.Warn("The state file could not be read; starting with an empty one.");
            return new ServiceState();
        }
    }

    public bool Save(ServiceState state)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state, Json);
            if (bytes.Length > ServiceFolders.MaxStateBytes)
            {
                log.Warn("The state is larger than allowed and was not saved.");
                return false;
            }

            // Every level is checked again before every write: the folder is trusted at the moment of writing, not at start.
            if (!folders.EnsureRoot())
            {
                log.Warn("The service folder is not trusted; the state was not saved.");
                return false;
            }

            var temp = Path.Combine(folders.Root, "state." + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, folders.StatePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            log.Warn("The state could not be saved: " + ex.GetType().Name);
            return false;
        }
    }
}
