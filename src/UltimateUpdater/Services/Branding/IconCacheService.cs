using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace UltimateUpdater.Services.Branding;

/// <summary>
/// Finds the icon an update should be shown with. The app's own icon always wins: the package logo of a
/// Store app, then the Uninstall entry's DisplayIcon, then the main executable in its install directory,
/// then whatever the source itself keeps (Steam stores an icon per game). Only when none of that exists
/// does the row fall back to a lettered tile.
/// </summary>
public sealed partial class IconCacheService
{
    private const int MaxCacheAgeDays = 30;
    private const long MaxCacheBytes = 50 * 1024 * 1024;

    /// <summary>
    /// Caps the in-memory cache, negative (null) results included. A few hundred is comfortably above one
    /// scan's row count, so the hit rate stays without an unbounded cache.
    /// </summary>
    private const int MaxMemoryCacheEntries = 300;

    /// <summary>Shorter names match far too much ("R", "Go"), so partial matching starts here.</summary>
    private const int MinimumPartialMatchLength = 4;

    /// <summary>
    /// CleanupCache re-runs every this many disk writes, so a long session stays within the 50 MB/30-day cap
    /// without paying the directory enumeration on every icon write.
    /// </summary>
    private const int CleanupEveryNWrites = 100;

    /// <summary>
    /// Part of every cache file name. Raise it whenever the lookup rules change so files written by an
    /// older rule (a Python script launcher cached for a pip package) are never read again; they age
    /// out through <see cref="CleanupCache"/> like any other unused file.
    /// </summary>
    internal const string CacheKeyVersion = "v5";

    private int _writesSinceCleanup;

    /// <summary>Executables that live beside an app but are never the app itself.</summary>
    private static readonly string[] NotTheApplication =
    [
        "unins", "uninstall", "setup", "install", "vcredist", "vc_redist", "dotnet",
        "crashpad", "crashhandler", "crashreporter", "updater", "update", "helper", "notification",
    ];

    /// <summary>Concurrent: icon resolution runs on the thread pool and several batches can overlap.</summary>
    private readonly ConcurrentDictionary<string, BitmapSource?> _memoryCache = new();

    /// <summary>Insertion order for the eviction below: a plain FIFO cap, not a true LRU.</summary>
    private readonly ConcurrentQueue<string> _memoryCacheOrder = new();

    /// <summary>
    /// The Uninstall keys are read once rather than per row: walking both hives for a few hundred rows would
    /// be tens of thousands of registry opens per scan.
    /// </summary>
    private volatile Lazy<IReadOnlyList<InstalledApp>> _installedApps;

    private readonly Func<IReadOnlyList<InstalledApp>> _readInstalledApps;

    private readonly LoggingService _logging;
    private readonly StartMenuShortcuts _startMenu;
    private readonly DriverVendorTools _driverTools;
    private readonly PackagedAppLogos _packages;
    private readonly Lazy<IReadOnlyList<string>> _pathFolders;

    internal sealed record InstalledApp(string Name, string? IconValue, string? InstallLocation);

    /// <summary>A file to take an icon from: either an icon resource at an index, or a plain image.</summary>
    internal sealed record IconSource(string Path, int Index, bool IsImageFile, System.Windows.Media.Color? Plate = null);

    public IconCacheService(LoggingService logging)
        : this(logging, null, null, null)
    {
    }

    /// <summary>The places an icon can come from beyond the registry are injectable so tests never depend on
    /// this PC's Start menu, PATH or driver tools.</summary>
    internal IconCacheService(
        LoggingService logging,
        StartMenuShortcuts? startMenu,
        DriverVendorTools? driverTools,
        IReadOnlyList<string>? pathFolders,
        PackagedAppLogos? packages = null,
        Func<IReadOnlyList<InstalledApp>>? installedApps = null)
    {
        _logging = logging;
        _packages = packages ?? new PackagedAppLogos(WindowsRegistryView.Instance);
        _startMenu = startMenu ?? new StartMenuShortcuts(StartMenuShortcuts.DefaultFolders());
        _driverTools = driverTools ?? new DriverVendorTools();
        _pathFolders = new Lazy<IReadOnlyList<string>>(() => pathFolders ?? ReadPathFolders());
        _readInstalledApps = installedApps ?? ReadInstalledApps;
        _installedApps = new Lazy<IReadOnlyList<InstalledApp>>(_readInstalledApps);
        CleanupCache();
    }

    /// <summary>
    /// Returns null (never throws) if no icon could be resolved; the caller shows a fallback glyph.
    /// <paramref name="executableHint"/> is the row's open target where that is a real executable
    /// (the launcher rows): its icon is used only when nothing better was found.
    /// </summary>
    public BitmapSource? GetIcon(string sourceId, string itemId, string displayName, string? executableHint = null)
    {
        // A library from a package manager has no icon of its own: the row shows the ecosystem's mark.
        if (BrandIcons.IsLibrarySource(sourceId))
            return null;

        var cacheKey = CacheKey(sourceId, itemId);
        return Resolve(cacheKey, () => FindIconSource(sourceId, itemId, displayName, executableHint));
    }

    /// <summary>
    /// The icon of one entry of the uninstaller list, from what that entry itself names: the Store logo of a packaged app,
    /// then its Uninstall entry's icon (<paramref name="displayIcon"/>), then the main executable in its install folder,
    /// then (a Steam game) Steam's cached icon. Null (never throws) when none is found; the row shows its kind's symbol.
    /// Reads files and the registry, so call it off the UI thread.
    /// </summary>
    public BitmapSource? GetEntryIcon(
        string entryKey, string name, string? displayIcon, string? installLocation, bool isStoreApp, string? steamAppId = null,
        string? packageFamilyName = null) =>
        Resolve(
            CacheKey("uninstall", entryKey),
            () => FindEntryIconSource(name, displayIcon, installLocation, isStoreApp, steamAppId, packageFamilyName));

    internal IconSource? FindEntryIconSource(
        string name, string? displayIcon, string? installLocation, bool isStoreApp, string? steamAppId, string? packageFamilyName = null)
    {
        if (isStoreApp && _packages.Find(name, packageFamilyName) is { } packaged)
            return new IconSource(packaged.Path, 0, IsImageFile: !packaged.IsExecutable, packaged.Plate);

        if (ParseIconValue(displayIcon) is { } declared)
            return declared;

        if (MainExecutableIn(installLocation, name) is { } executable && HasIconResource(executable, 0))
            return new IconSource(executable, 0, IsImageFile: false);

        return steamAppId is { Length: > 0 } ? SteamGameIcon(steamAppId) : null;
    }

    private BitmapSource? Resolve(string cacheKey, Func<IconSource?> find)
    {
        if (_memoryCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var diskPath = Path.Combine(AppPaths.IconCacheDirectory, cacheKey + ".png");
        var resolved = TryLoadFromDisk(diskPath) ?? ExtractAndCache(find, diskPath);

        _memoryCache[cacheKey] = resolved;
        _memoryCacheOrder.Enqueue(cacheKey);
        TrimMemoryCache();
        return resolved;
    }

    /// <summary>
    /// Forgets what the Uninstall keys listed and every "no icon" answer, so a program installed or moved since
    /// the last pass is found by the next lookup instead of showing the lettered tile until the app restarts.
    /// Called when a scan starts; icons that were found stay cached.
    /// </summary>
    public void ResetInstalledApps()
    {
        _installedApps = new Lazy<IReadOnlyList<InstalledApp>>(_readInstalledApps);

        foreach (var pair in _memoryCache)
        {
            if (pair.Value is null)
                _memoryCache.TryRemove(pair);
        }
    }

    /// <summary>Oldest-first eviction back down to the cap. Cheap, and good enough for a soft bound.</summary>
    private void TrimMemoryCache()
    {
        while (_memoryCache.Count > MaxMemoryCacheEntries && _memoryCacheOrder.TryDequeue(out var oldest))
            _memoryCache.TryRemove(oldest, out _);
    }

    private BitmapSource? ExtractAndCache(Func<IconSource?> find, string diskPath)
    {
        var source = find();
        if (source is null)
            return null;

        var bitmap = source.IsImageFile ? LoadImageFile(source.Path) : ExtractIconBitmap(source);
        if (bitmap is not null && source.Plate is { } plate)
            bitmap = PackagedAppLogos.OnPlate(bitmap, plate);

        if (bitmap is null)
            return null;

        try
        {
            SaveToDisk(bitmap, diskPath);

            // Test-then-reset would let two threads crossing the threshold at once both pass and run CleanupCache
            // concurrently over the same folder. The modulo is exact and atomic: only the increment landing on a
            // multiple of CleanupEveryNWrites triggers a cleanup.
            if (System.Threading.Interlocked.Increment(ref _writesSinceCleanup) % CleanupEveryNWrites == 0)
                CleanupCache();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.Warn($"Icon cache write failed: {ex.Message}");
        }

        return bitmap;
    }

}
