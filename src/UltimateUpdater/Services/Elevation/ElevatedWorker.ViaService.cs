using System.IO;
using UltimateUpdater.Models;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Install;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Services.Sources.Windows;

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
    /// upgradable (nothing for an uninstall or a fresh install), and the source set that produced the listing. Only
    /// sources that need administrator rights are listed at all (a user-level source would run its tool, and whatever
    /// a user-writable location makes it load, with administrator rights and no prompt). Any other worker gets the job
    /// back unchanged.
    /// </summary>
    private static async Task<(InstallJob? Job, IReadOnlyList<IUpdateSource>? Sources)> LimitToOwnListingAsync(
        InstallJob? job, LoggingService logging, CancellationToken cancellationToken)
    {
        if (ViaServiceScope is not { } scope || job?.Items is null)
            return (job, null);

        if (job.Action != InstallAction.Install)
        {
            logging.Warn("A worker started by the service installs updates only; the job was refused.");
            return (null, null);
        }

        var sources = SourceRegistry.CreateAll(logging);
        job.Items = await LimitItemsAsync(job.Items, sources, scope, logging, cancellationToken);
        return (job, sources);
    }

    /// <summary>
    /// Lists the sources the job names (only those that need administrator rights) and rebuilds each item from the
    /// worker's own entry: whatever the pipe carried beyond the two ids (versions, source, scope, a rollback pin) is
    /// never used, an item that asks for a pin or a scope is dropped, and a package the user ignored or snoozed
    /// (<see cref="ServiceAdminScope.ExcludedKeys"/>) is dropped.
    /// </summary>
    internal static async Task<List<InstallJobItem>> LimitItemsAsync(
        IReadOnlyList<InstallJobItem> items, IReadOnlyList<IUpdateSource> sources, ServiceAdminScope scope,
        LoggingService logging, CancellationToken cancellationToken)
    {
        var wanted = items.Where(item => item?.SourceId is not null && InstallQueue.NeedsElevation(item.SourceId))
            .Select(item => item.SourceId).ToHashSet(StringComparer.Ordinal);
        var listed = new Dictionary<(string SourceId, string ItemId), UpdateItem>();

        foreach (var source in sources.Where(source => wanted.Contains(source.Id)))
        {
            try
            {
                if (!await source.IsAvailableAsync(cancellationToken))
                    continue;

                await foreach (var found in source.ScanAsync(cancellationToken))
                    listed.TryAdd((source.Id, found.Id), found);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logging.Warn($"The listing of '{source.Id}' failed for a worker started by the service: {ex.Message}");
            }
        }

        var excluded = scope.ExcludedKeys.ToHashSet(StringComparer.Ordinal);
        var kept = new List<InstallJobItem>();
        var taken = new HashSet<(string, string)>();
        foreach (var item in items)
        {
            if (item?.SourceId is null || item.ItemId is null)
                continue;

            if (item.PinnedVersion is not null || item.Scope is not null)
            {
                logging.Warn($"'{item.ItemId}' asks for a pinned version or a scope; a worker started by the service never does that, the item was dropped.");
                continue;
            }

            if (!listed.TryGetValue((item.SourceId, item.ItemId), out var own) || !taken.Add((item.SourceId, item.ItemId)))
                continue;

            var packageKey = $"{own.SourceId}:{own.Id}";
            if (excluded.Contains(packageKey)
                || (!string.IsNullOrEmpty(own.AvailableVersion) && excluded.Contains($"{packageKey}@{own.AvailableVersion}")))
            {
                logging.Info($"'{own.Id}' is ignored or on hold in the account's settings; the item was dropped.");
                continue;
            }

            kept.Add(new InstallJobItem
            {
                SourceId = own.SourceId,
                ItemId = own.Id,
                Name = own.Name,
                InstalledVersion = own.InstalledVersion,
                AvailableVersion = own.AvailableVersion,
                PackageSource = own.Meta.TryGetValue(WingetSource.SourceMetaKey, out var packageSource) ? packageSource : null,
            });
        }

        if (kept.Count != items.Count)
            logging.Warn($"{items.Count - kept.Count} item(s) are not in the fresh listing of this worker, were excluded or asked for more than allowed, and were dropped.");

        return kept;
    }
}
