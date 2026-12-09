using System.IO;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    /// <summary>The dotnet folders the old-.NET row looks at; tests point it at a sandbox.</summary>
    internal Func<IReadOnlyList<DotnetRoot>> DotnetRoots { get; set; } = DotnetVersionDiscovery.MachineRoots;

    /// <summary>The host to run for one folder (a plain file, no link on the way) or null; tests replace it.</summary>
    internal Func<DotnetRoot, string?> DotnetHostResolver { get; set; } = DotnetVersionDiscovery.HostOf;

    /// <summary>The machine-wide uninstall entries the .NET installations are matched against; tests replace it.</summary>
    internal Func<IReadOnlyList<InstalledProgramEntry>> MachinePrograms { get; set; } = ReadMachineUninstallEntries;

    /// <summary>The elevated helper the removal of a machine-wide setup goes through (set by the cleanup window's view
    /// model); null in a process that has none, where a removal fails with the usual "could not start" reason.</summary>
    internal ElevatedHost? UninstallHost { get; set; }

    /// <summary>
    /// Removes the entries through the uninstaller's own runner (plan, elevation, "is it gone" check); tests replace it.
    /// The token stops the run the way the uninstaller window's Stop does: nothing new starts, the running setup finishes.
    /// </summary>
    internal Func<IReadOnlyList<InstalledProgramEntry>, Action<UninstallEntryUpdate>?, CancellationToken,
        Task<IReadOnlyList<UninstallEntryResult>>>? DotnetUninstaller { get; set; }

    private Task<IReadOnlyList<UninstallEntryResult>> UninstallDotnetEntries(
        IReadOnlyList<InstalledProgramEntry> entries, Action<UninstallEntryUpdate>? onUpdate, CancellationToken cancellationToken)
    {
        if (DotnetUninstaller is not null)
            return DotnetUninstaller(entries, onUpdate, cancellationToken);

        var runner = new UninstallerBackend(logging, UninstallHost)
            .CreateRunner(entry => UninstallPlanner.Plan(entry, new FileSystemUninstallProbe()));
        using var stop = cancellationToken.Register(runner.Stop);
        return runner.RunAsync(entries, onUpdate, CancellationToken.None);
    }

    private static IReadOnlyList<InstalledProgramEntry> ReadMachineUninstallEntries()
    {
        var result = new List<InstalledProgramEntry>();
        var registry = WindowsRegistryView.Instance;
        foreach (var root in WindowsRegistryRoots.Uninstall.Where(r => r.StartsWith(@"HKLM\", StringComparison.Ordinal)))
        {
            foreach (var name in registry.SubKeyNames(root))
            {
                if (InstalledProgramInventory.ReadEntry(registry, $"{root}\\{name}", UninstallScope.Machine) is { } entry)
                    result.Add(entry);
            }
        }

        return result;
    }

    /// <summary>The installations a newer one has replaced, each with its uninstall entry. Read only; an unreadable dotnet
    /// folder gives nothing.</summary>
    private async Task<IReadOnlyList<DotnetCandidate>> DiscoverOldDotnetAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<DotnetInstall> installed;
        try
        {
            installed = await DotnetVersionDiscovery.ListAsync(DotnetRoots(), (exe, arguments, timeout, token) => ToolRunner(exe, arguments, timeout, token, null), DotnetHostResolver, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException or UnauthorizedAccessException)
        {
            logging.Info($"Cleanup: the installed .NET versions could not be listed: {ex.Message}");
            return [];
        }

        return installed.Count == 0
            ? []
            : DotnetVersionDiscovery.FindSuperseded(installed, MachinePrograms());
    }

    /// <summary>One row per superseded installation: its version folder as the identity, its uninstall name as the label and
    /// the folder's measured size. Nothing is ticked by the window; the user picks what goes.</summary>
    private CleanupScanResult ScanOldDotnetVersions(CancellationToken cancellationToken)
    {
        var candidates = DiscoverOldDotnetAsync(cancellationToken).GetAwaiter().GetResult();
        var entries = candidates
            .Select(c => new CleanupEntry(
                c.Install.Folder, c.Entry.Name, MeasureFolder(c.Install.Folder, cancellationToken), 0,
                DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.InstallLeftovers))
            .ToList();
        return new CleanupScanResult(entries.Sum(e => e.Bytes), entries.Count, 0) { Entries = entries };
    }

    private static long MeasureFolder(string folder, CancellationToken cancellationToken) =>
        Directory.Exists(folder) ? DirectorySizeWalker.Measure(folder, DirectorySizeWalker.DefaultMaxDepth, 200_000, cancellationToken) : 0;

    /// <summary>
    /// Uninstalls exactly the installations the user saw and left ticked. The set is checked against a fresh discovery right
    /// before: a folder that is no longer superseded (a newer one was removed meanwhile) or has no single matching uninstall
    /// entry is left alone. Each removal is the uninstaller's own (the same plan, the same elevated helper, the same
    /// "is it gone" check). Nothing runs in an elevated process, and an empty set removes nothing.
    /// </summary>
    private async Task<CleanupOutcome> CleanOldDotnetVersionsAsync(
        IReadOnlyCollection<string>? confirmedEntryPaths, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
    {
        if (confirmedEntryPaths is not { Count: > 0 })
            return new CleanupOutcome(0, 0, 0);

        if (ElevationService.IsElevatedWorkerProcess || ElevationService.IsElevated)
        {
            logging.Warn("Cleanup: the old .NET versions were left as they are; an elevated run never starts a setup.");
            return CleanupOutcome.Failure();
        }

        var wanted = new HashSet<string>(confirmedEntryPaths, StringComparer.OrdinalIgnoreCase);
        var chosen = (await DiscoverOldDotnetAsync(cancellationToken))
            .Where(c => wanted.Contains(c.Install.Folder))
            .ToList();
        if (chosen.Count == 0)
            return new CleanupOutcome(0, 0, 0);

        var before = chosen.ToDictionary(c => c.Entry.Key, c => MeasureFolder(c.Install.Folder, cancellationToken), StringComparer.OrdinalIgnoreCase);
        var byKey = chosen.ToDictionary(c => c.Entry.Key, StringComparer.OrdinalIgnoreCase);
        var done = 0;
        long freed = 0;
        var removed = 0;
        var failed = 0;

        void OnUpdate(UninstallEntryUpdate update)
        {
            if (update.State == UninstallEntryState.Running && byKey.TryGetValue(update.Entry.Key, out var running))
                progress?.Report(new CleanupProgress(running.Entry.Name, done * 100 / chosen.Count, freed));
        }

        IReadOnlyList<UninstallEntryResult> results;
        try
        {
            results = await UninstallDotnetEntries([.. chosen.Select(c => c.Entry)], OnUpdate, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException or UnauthorizedAccessException)
        {
            logging.Warn($"Cleanup: the old .NET versions could not be removed: {ex.Message}");
            return CleanupOutcome.Failure();
        }

        foreach (var result in results)
        {
            if (!byKey.TryGetValue(result.Entry.Key, out var candidate))
                continue;

            if (result.Outcome is UninstallOutcome.Removed or UninstallOutcome.NeedsRestart)
            {
                removed++;
                freed += Math.Max(0, before[result.Entry.Key] - MeasureFolder(candidate.Install.Folder, CancellationToken.None));
            }
            else if (result.Outcome == UninstallOutcome.Failed)
            {
                failed++;
                logging.Info($"Cleanup: '{result.Entry.Name}' was not removed: {result.Reason}");
            }

            done++;
            progress?.Report(new CleanupProgress(result.Entry.Name, done * 100 / chosen.Count, freed));
        }

        return new CleanupOutcome(freed, removed, failed, WasStopped: cancellationToken.IsCancellationRequested);
    }
}
