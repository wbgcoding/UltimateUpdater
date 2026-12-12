using System.IO;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Branding;
using UltimateUpdater.Services.Cleanup;
namespace UltimateUpdater.Services.Uninstall;

/// <summary>One installed entry with what the window shows about it: how it would be removed and how much care it deserves.</summary>
public sealed record UninstallListing(InstalledProgramEntry Entry, UninstallPlan Plan, UninstallRisk Risk);

/// <summary>The saved listing of the last full read, rated again with today's rules, and when it was saved.</summary>
public sealed record UninstallCachedListing(IReadOnlyList<UninstallListing> Listings, DateTimeOffset SavedAt);

/// <summary>What the uninstaller window needs from the machine, so its view model runs without one in a test.</summary>
public interface IUninstallerBackend
{
    /// <summary>Every installed entry with its plan and rating. Slow (registry, winget, Store packages): never called on the UI thread.</summary>
    Task<IReadOnlyList<UninstallListing>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The listing for opening the window: <see cref="ListAsync"/>, or the result of a read the app already did in the
    /// background a moment ago. Either way the listing is saved by the time it returns (once per open). A reload button
    /// asks <see cref="ListAsync"/>, for a fresh read.
    /// </summary>
    async Task<IReadOnlyList<UninstallListing>> ListForOpenAsync(CancellationToken cancellationToken)
    {
        var listings = await ListAsync(cancellationToken);
        await SaveCacheAsync([.. listings.Select(listing => listing.Entry)]);
        return listings;
    }

    /// <summary>The saved listing of the last full read, or null when there is none or it cannot be read. Never throws.</summary>
    Task<UninstallCachedListing?> LoadCacheAsync(CancellationToken cancellationToken) => Task.FromResult<UninstallCachedListing?>(null);

    /// <summary>The cheap first check of the saved rows: the ones that are certainly gone are dropped, nothing is added.</summary>
    Task<IReadOnlyList<UninstallListing>> RecheckAsync(IReadOnlyList<UninstallListing> cached, CancellationToken cancellationToken) =>
        Task.FromResult(cached);

    /// <summary>Saves the entries as the listing of the last full read. Never throws; a listing that cannot be saved is only a missed head start.</summary>
    Task SaveCacheAsync(IReadOnlyList<InstalledProgramEntry> entries) => Task.CompletedTask;

    /// <summary>The runner for one batch; the plan is the one <see cref="ListAsync"/> showed.</summary>
    UninstallRunner CreateRunner(Func<InstalledProgramEntry, UninstallPlan> plan);

    /// <summary>What the removed programs left behind (folders, registry keys, shortcuts); only programs with something left appear. Slow: never called on the UI thread.</summary>
    Task<IReadOnlyList<UninstallLeftoverGroup>> FindLeftoversAsync(
        IReadOnlyList<InstalledProgramEntry> removed, CancellationToken cancellationToken);

    /// <summary>
    /// The services, scheduled tasks and autostart entries that still start a file inside a removed program's install
    /// folder. Read only; the default finds none. Slow: never called on the UI thread.
    /// </summary>
    Task<IReadOnlyList<UninstallResidue>> FindResidueAsync(
        IReadOnlyList<InstalledProgramEntry> removed, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<UninstallResidue>>([]);

    /// <summary>Removes the given leftovers (the ticked ones). Items that could not be removed count as skipped.</summary>
    Task<UninstallLeftoverResult> RemoveLeftoversAsync(
        IReadOnlyList<UninstallLeftoverGroup> groups, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the old program folders the leftover search found and the user ticked (to the recycle bin, each one
    /// judged again right before). The default removes nothing and counts every path as skipped.
    /// </summary>
    Task<UninstallLeftoverResult> RemoveOldProgramFoldersAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        Task.FromResult(new UninstallLeftoverResult(0, paths.Count, 0));

    /// <summary>The setting that decides when a run gets a restore point.</summary>
    UninstallBackupMode BackupMode { get; }

    /// <summary>Creates the restore point of a run, or reports the one within the last 24 hours that covers it. Slow, may raise the UAC prompt.</summary>
    Task<UninstallRestorePointResult> CreateRestorePointAsync(CancellationToken cancellationToken);

    /// <summary>Writes the history line of an entry the run removed.</summary>
    void RecordRemoved(InstalledProgramEntry entry);

    /// <summary>
    /// Raised with the line that says what the Windows admin prompt is for while it is up, and with an empty text once it
    /// is answered. May come from any thread. The default never raises it.
    /// </summary>
    event Action<string>? ElevationPromptChanged
    {
        add { }
        remove { }
    }

    /// <summary>The icon of an entry (its app's, its Store logo), or null when it has none and the row shows its kind's symbol. Reads files: never called on the UI thread.</summary>
    System.Windows.Media.Imaging.BitmapSource? ResolveIcon(InstalledProgramEntry entry) => null;
}

/// <summary>The real machine behind <see cref="IUninstallerBackend"/>.</summary>
public sealed class UninstallerBackend(
    LoggingService logging, ElevatedHost? elevated, SettingsService? settings = null, HistoryService? history = null,
    UninstallListingPrefetch? prefetch = null, IconCacheService? icons = null) : IUninstallerBackend
{
    public System.Windows.Media.Imaging.BitmapSource? ResolveIcon(InstalledProgramEntry entry) =>
        icons?.GetEntryIcon(
            entry.Key, entry.Name, entry.DisplayIcon, entry.InstallLocation, entry.Kind == UninstallEntryKind.StoreApp,
            UninstallEntryOrigin.SteamAppId(entry), entry.PackageFamilyName);

    private readonly UninstallLeftoverService _leftovers = new(
        logging, elevated, settings is { } current ? () => current.Current.RegistryCleanup : null);

    private readonly UninstallRestorePointService _restorePoint = new(logging, elevated);

    private Action<string>? _elevationPromptChanged;

    /// <summary>The host's prompt events are hooked only while a window listens, so a closed window leaves nothing on the shared helper.</summary>
    public event Action<string>? ElevationPromptChanged
    {
        add
        {
            if (_elevationPromptChanged is null && elevated is not null)
            {
                elevated.BeforePrompt += OnPromptShown;
                elevated.PromptEnded += OnPromptEnded;
            }

            _elevationPromptChanged += value;
        }
        remove
        {
            _elevationPromptChanged -= value;
            if (_elevationPromptChanged is null && elevated is not null)
            {
                elevated.BeforePrompt -= OnPromptShown;
                elevated.PromptEnded -= OnPromptEnded;
            }
        }
    }

    private void OnPromptShown(ElevationSummary summary) =>
        _elevationPromptChanged?.Invoke(summary.LineText(UltimateUpdater.Resources.Strings.Get));

    private void OnPromptEnded() => _elevationPromptChanged?.Invoke(string.Empty);

    public UninstallBackupMode BackupMode => settings?.Current.Install.UninstallBackup ?? UninstallBackupMode.Automatic;

    public Task<UninstallRestorePointResult> CreateRestorePointAsync(CancellationToken cancellationToken) =>
        _restorePoint.EnsureAsync(cancellationToken);

    public void RecordRemoved(InstalledProgramEntry entry) => history?.Append(HistoryForRemoved(entry));

    /// <summary>The history line of a removed entry: the program's own version, no target version, no download size.</summary>
    internal static HistoryEntry HistoryForRemoved(InstalledProgramEntry entry) => new()
    {
        Timestamp = DateTimeOffset.Now,
        SourceId = "uninstaller",
        ItemId = entry.Key,
        Name = entry.Name,
        FromVersion = string.IsNullOrWhiteSpace(entry.Version) ? null : entry.Version,
        SizeBytes = entry.SizeBytes,
        Success = true,
        Action = "uninstall",
        WingetId = HistoryEntry.SafeWingetId(entry.WingetId),
    };

    public Task<IReadOnlyList<UninstallLeftoverGroup>> FindLeftoversAsync(
        IReadOnlyList<InstalledProgramEntry> removed, CancellationToken cancellationToken) =>
        _leftovers.FindAsync(removed, cancellationToken);

    public async Task<IReadOnlyList<UninstallResidue>> FindResidueAsync(
        IReadOnlyList<InstalledProgramEntry> removed, CancellationToken cancellationToken)
    {
        var installed = await Task.Run(
            () => _leftovers.ReadClaimsAsync([.. removed.Select(entry => entry.Key)], cancellationToken), cancellationToken);
        return await new UninstallResidueScanner(new Startup.StartupInventory(logging), logging)
            .FindAsync(removed, installed, cancellationToken);
    }

    public async Task<UninstallLeftoverResult> RemoveOldProgramFoldersAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var target = CleanupCatalog.Build().First(candidate => candidate.Id == "leftover-programs");
        var outcome = await new CleanupService(logging).CleanAsync(target, null, cancellationToken, selectedLeftoverPaths: paths);
        if (HistoryForOldProgramFolders(outcome, LocalizationService.Instance[target.TitleKey]) is { } line)
            history?.Append(line);

        return new UninstallLeftoverResult(outcome.DeletedFiles, outcome.SkippedFiles, outcome.FreedBytes);
    }

    /// <summary>The history line of old program folders moved into the quarantine, so the history can restore them; null when nothing was quarantined.</summary>
    internal static HistoryEntry? HistoryForOldProgramFolders(CleanupOutcome outcome, string name)
    {
        var user = QuarantineStore.IsFolderName(outcome.QuarantineUserFolder) ? outcome.QuarantineUserFolder : null;
        var machine = QuarantineStore.IsFolderName(outcome.QuarantineMachineFolder) ? outcome.QuarantineMachineFolder : null;
        return user is null && machine is null ? null : HistoryForLeftovers(new QuarantinedLeftovers(name, user, machine));
    }

    public async Task<UninstallLeftoverResult> RemoveLeftoversAsync(
        IReadOnlyList<UninstallLeftoverGroup> groups, CancellationToken cancellationToken)
    {
        var result = await _leftovers.RemoveAsync(groups, cancellationToken);
        foreach (var quarantined in result.QuarantinedOrEmpty)
            history?.Append(HistoryForLeftovers(quarantined));

        return result;
    }

    /// <summary>The history line of one program's removed leftovers: it keeps the quarantine folder names so the history can restore them.</summary>
    internal static HistoryEntry HistoryForLeftovers(QuarantinedLeftovers quarantined) => new()
    {
        Timestamp = DateTimeOffset.Now,
        SourceId = "uninstaller",
        ItemId = quarantined.Program,
        Name = quarantined.Program,
        Success = true,
        Action = "leftovers",
        QuarantineUser = quarantined.UserFolder,
        QuarantineMachine = quarantined.MachineFolder,
    };

    public Task<UninstallCachedListing?> LoadCacheAsync(CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            var content = UninstallCache.Default().Load();
            return content is null
                ? null
                : new UninstallCachedListing(Rate(content.Entries, new FileSystemUninstallProbe(), WindowsDirectory), content.SavedAt);
        },
        cancellationToken);

    public Task<IReadOnlyList<UninstallListing>> RecheckAsync(IReadOnlyList<UninstallListing> cached, CancellationToken cancellationToken) =>
        Task.Run(
            () =>
            {
                var kept = UninstallCacheRecheck.Keep(
                    [.. cached.Select(listing => listing.Entry)], WindowsRegistryView.Instance, WindowsDirectory, File.Exists);
                var keptKeys = kept.Select(entry => entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return (IReadOnlyList<UninstallListing>)[.. cached.Where(listing => keptKeys.Contains(listing.Entry.Key))];
            },
            cancellationToken);

    public Task SaveCacheAsync(IReadOnlyList<InstalledProgramEntry> entries) => Task.Run(
        () =>
        {
            if (!UninstallCache.Default().Save(entries))
                logging.Warn("Uninstaller: the listing could not be saved for the next start.");
        });

    private static string WindowsDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>The background read of this session when it is running or fresh (it saved the listing itself), else a read of its own, saved here.</summary>
    public async Task<IReadOnlyList<UninstallListing>> ListForOpenAsync(CancellationToken cancellationToken)
    {
        if (prefetch is not null && await prefetch.TryTakeAsync(cancellationToken) is { } taken)
            return taken;

        var listings = await ListAsync(cancellationToken);
        await SaveCacheAsync([.. listings.Select(listing => listing.Entry)]);
        return listings;
    }

    public Task<IReadOnlyList<UninstallListing>> ListAsync(CancellationToken cancellationToken) => Task.Run(
        async () =>
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var phases = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();
            void Note(string name, long ms) => phases[name] = ms;

            // Every part reads on its own pool thread, side by side: the hotfix list (WMI), the driver store (SetupAPI),
            // winget and the Store packages each take seconds on a full machine, so in a row they added up.
            var fixes = InstalledProgramInventory.Timed(
                "hotfixes", () => Task.FromResult(new WindowsUpdateLister(logging).ReadQuickFixes(cancellationToken)), Note);
            var drivers = InstalledProgramInventory.Timed(
                "drivers", () => Task.FromResult(DriverEntries(new SetupApiDriverInventoryProvider(logging.Warn), cancellationToken)), Note);

            // When the rest of the read fails first these are never awaited: their failures must not go unobserved.
            foreach (var side in new Task[] { fixes, drivers })
            {
                _ = side.ContinueWith(
                    finished => _ = finished.Exception, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            var inventory = new InstalledProgramInventory(
                WindowsRegistryView.Instance, new AppxPackageReader(), new WingetListReader());
            var programs = await inventory.ReadAsync(cancellationToken, Note);
            var entries = UninstallEntryOrigin.MarkEmptyFolders(programs, UninstallEntryOrigin.IsEmptyFolder);
            entries =
            [
                .. entries,
                .. await drivers,
                .. UpdateEntries(WindowsRegistryView.Instance, await fixes, key => LocalizationService.Instance[key]),
            ];

            // One pass over the merged list: classic programs and Store apps (the Store ones come from their own reader).
            entries = GameDetector.Mark(entries, File.Exists);

            var rateStarted = timer.ElapsedMilliseconds;
            var listings = Rate(entries, new FileSystemUninstallProbe(), WindowsDirectory);
            Note("rate", timer.ElapsedMilliseconds - rateStarted);
            logging.Info(
                $"uninstaller read: {listings.Count} rows in {timer.ElapsedMilliseconds} ms ("
                + string.Join(", ", phases.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} {pair.Value}"))
                + $"), games {entries.Count(entry => entry.IsGame)}");
            return listings;
        },
        cancellationToken);

    /// <summary>The installed Windows updates as entries, read from the registry (no elevation, no DISM). The elevated
    /// worker checks permanence before it removes one.</summary>
    internal static IReadOnlyList<InstalledProgramEntry> UpdateEntries(
        IRegistryView registry, IReadOnlyList<QuickFix> quickFixes, Func<string, string> text) =>
        WindowsUpdateDiscovery.ToEntries(WindowsUpdateRegistryReader.Read(registry), quickFixes, text);

    /// <summary>The third-party driver packages as entries. A driver inventory that cannot be read lists no driver at
    /// all (never a guess about which are in use).</summary>
    internal IReadOnlyList<InstalledProgramEntry> DriverEntries(IDriverInventoryProvider provider, CancellationToken cancellationToken)
    {
        try
        {
            var devices = provider.GatherDevices(cancellationToken);
            var packages = provider.GatherPackages(cancellationToken);
            return [.. DriverUninstallDiscovery.List(devices, packages).Select(DriverUninstallDiscovery.ToEntry)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logging.Warn($"Driver list failed: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// Plans and rates every entry, in the entries' order. Pure apart from the probe the planner reads installers with;
    /// that read (the head of each uninstaller) is what makes it slow on a cold disk, so a few entries are planned at once.
    /// </summary>
    internal static IReadOnlyList<UninstallListing> Rate(
        IReadOnlyList<InstalledProgramEntry> entries, IUninstallFileProbe probe, string windowsDirectory)
    {
        var listings = new UninstallListing[entries.Count];
        Parallel.For(
            0, entries.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 },
            index => listings[index] = RateOne(entries[index], probe, windowsDirectory));
        return listings;
    }

    private static UninstallListing RateOne(InstalledProgramEntry entry, IUninstallFileProbe probe, string windowsDirectory)
    {
        var plan = UninstallPlanner.Plan(entry, probe);
        var risk = UninstallRiskClassifier.Classify(new UninstallRiskInput
        {
            Kind = entry.Kind,
            DisplayName = entry.Name,
            Publisher = entry.Publisher,
            PackageFamilyName = entry.PackageFamilyName,
            Scope = entry.Scope,
            Method = plan.Method,
            UninstallKeyName = KeyName(entry.Key),
            InstallLocation = entry.InstallLocation,
            WindowsDirectory = windowsDirectory,
            IsGame = entry.IsGame,
        });
        return new UninstallListing(entry, plan, risk);
    }

    private static string KeyName(string key)
    {
        var split = key.LastIndexOf('\\');
        return split >= 0 ? key[(split + 1)..] : key;
    }

    public UninstallRunner CreateRunner(Func<InstalledProgramEntry, UninstallPlan> plan)
    {
        var gone = new UninstallGoneCheck(WindowsRegistryView.Instance, new AppxPackageReader());
        IUninstallExecutor machine = elevated is null
            ? new UnavailableExecutor()
            : new ElevatedUninstallExecutor(elevated, logging);
        return new UninstallRunner(
            plan, machine, new InProcessUninstallExecutor(logging), gone.IsGoneAsync,
            key => LocalizationService.Instance[key]);
    }

    /// <summary>No elevated helper in this process (a test host): a machine removal fails with the usual "could not start" reason.</summary>
    private sealed class UnavailableExecutor : IUninstallExecutor
    {
        public Task<UninstallExecutionResult> RunAsync(
            InstalledProgramEntry entry, UninstallPlan plan, CancellationToken cancellationToken, CancellationToken stopWhenIdle) =>
            Task.FromResult(new UninstallExecutionResult(null, "The elevated helper is not available."));
    }
}
