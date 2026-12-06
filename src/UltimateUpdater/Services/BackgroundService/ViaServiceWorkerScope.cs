using System.Security.Principal;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// Start-up of an elevated worker that the service started: it reads the protected config of the account it runs for
/// (read only, through the same owner, link and size checks the service applies) and limits itself to its admin scope.
/// </summary>
internal static class ViaServiceWorkerScope
{
    /// <summary>False when the account has no trusted config; the worker must then end without running anything.</summary>
    internal static bool TryApply(LoggingService logging)
    {
        string? sid;
        using (var identity = WindowsIdentity.GetCurrent())
            sid = identity.User?.Value;

        var store = new ServiceConfigStore(ServiceFolders.Default(), new ServiceLog(logging));
        var config = sid is null ? null : store.LoadOneReadOnly(sid);
        if (config is null)
        {
            logging.Error("A worker started by the service found no trusted config for its account; it ends without running anything.");
            return false;
        }

        ElevatedWorker.ViaServiceScope = config.AdminScope;
        return true;
    }
}
