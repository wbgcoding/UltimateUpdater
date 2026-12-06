using System.IO;
using UltimateUpdater.Models;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Install;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// The extra limits of a worker the background service started (<c>--via-service</c>): no consent prompt stood in front
/// of it, so it runs only what the account's protected config allows (<see cref="ViaServiceGate"/>), and an install only
/// for packages its own fresh scan lists as upgradable. A worker started by the consent prompt has none of these limits.
/// </summary>
public static partial class ElevatedWorker
{
    /// <summary>The admin scope of the account this worker was started for; null for every worker that is not via the service.</summary>
    internal static ServiceAdminScope? ViaServiceScope { get; set; }

    /// <summary>True (after telling the app the job is done) when this worker is limited and the job is outside the scope.</summary>
    private static bool RefuseOutsideServiceScope(ElevatedJob job, StreamWriter writer, LoggingService logging)
    {
        if (ViaServiceScope is not { } scope || ViaServiceGate.Allows(job.Kind, job.Payload, scope, out var reason))
            return false;

        logging.Warn($"Elevated job '{job.Kind}' refused for a worker started by the service: {reason}.");
        Send(writer, job.Id, new InstallProgressMessage { Type = "done" });
        return true;
    }

    /// <summary>
    /// For a worker started by the service: the install job reduced to the items this worker's own listing reports as
    /// upgradable (nothing for an uninstall or a fresh install), and the source set that produced the listing. Any other
    /// worker gets the job back unchanged.
    /// </summary>
    private static async Task<(InstallJob? Job, IReadOnlyList<IUpdateSource>? Sources)> LimitToOwnListingAsync(
        InstallJob? job, LoggingService logging, CancellationToken cancellationToken)
    {
        if (ViaServiceScope is null || job?.Items is null)
            return (job, null);

        if (job.Action != InstallAction.Install)
        {
            logging.Warn("A worker started by the service installs updates only; the job was refused.");
            return (null, null);
        }

        var sources = SourceRegistry.CreateAll(logging);
        var wanted = job.Items.Where(item => item is not null).Select(item => item.SourceId).ToHashSet(StringComparer.Ordinal);
        var listed = new HashSet<(string SourceId, string ItemId)>();

        foreach (var source in sources.Where(source => wanted.Contains(source.Id)))
        {
            try
            {
                if (!await source.IsAvailableAsync(cancellationToken))
                    continue;

                await foreach (var found in source.ScanAsync(cancellationToken))
                    listed.Add((source.Id, found.Id));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logging.Warn($"The listing of '{source.Id}' failed for a worker started by the service: {ex.Message}");
            }
        }

        var kept = job.Items.Where(item => item is not null && listed.Contains((item.SourceId ?? string.Empty, item.ItemId ?? string.Empty))).ToList();
        if (kept.Count != job.Items.Count)
            logging.Warn($"{job.Items.Count - kept.Count} item(s) are not in the fresh listing of this worker and were dropped.");

        job.Items = kept;
        return (job, sources);
    }
}
