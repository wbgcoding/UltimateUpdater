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
public sealed class IconCacheService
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

    /// <summary>
    /// The app's own icon first: its Uninstall entry, then its Start-menu shortcut, then its main executable,
    /// then (for command-line tools) the executable on PATH, and the source's own store last. A file only
    /// counts when it really carries an icon: an executable without one would show Windows' generic program
    /// icon and hide the brand mark the row would otherwise get.
    /// </summary>
    private IconSource? FindIconSource(string sourceId, string itemId, string displayName, string? executableHint)
    {
        // A driver has no application of its own; the vendor's control program is what the user knows it by.
        if (DriverVendorTools.IsDriverSource(sourceId) && FindDriverToolIcon(sourceId, displayName) is { } driverIcon)
            return driverIcon;

        // A Store app is named exactly by its package, which is stricter than any name match below, and it has
        // neither an Uninstall entry nor a shortcut file for those to find.
        if (_packages.Find(displayName) is { } packaged)
            return new IconSource(packaged.Path, 0, IsImageFile: !packaged.IsExecutable, packaged.Plate);

        var app = MatchInstalledApp(displayName);

        if (app is not null && ParseIconValue(app.IconValue) is { } declared)
            return declared;

        if (FromStartMenu(displayName) is { } shortcutIcon)
            return shortcutIcon;

        if (app is not null && MainExecutableIn(app.InstallLocation, displayName) is { } executable
            && HasIconResource(executable, 0))
        {
            return new IconSource(executable, 0, IsImageFile: false);
        }

        // Games are not in the Uninstall registry under their own name. Steam keeps their icons.
        if (sourceId == "steam" && SteamGameIcon(itemId) is { } steamIcon)
            return steamIcon;

        if (CommandLineSources.Contains(sourceId) && FromPath(itemId, displayName) is { } toolIcon)
            return toolIcon;

        // A launcher row's open target is the client executable itself; its icon beats the flat brand-mark tile.
        return IconSourceFromExecutable(executableHint);
    }

    /// <summary>
    /// Runtimes and tool managers whose own executable is the product, so it may sit on PATH. Library
    /// sources (pip, npm, gem, ...) are not here: see <see cref="BrandIcons.IsLibrarySource"/>.
    /// </summary>
    private static readonly HashSet<string> CommandLineSources = new(StringComparer.Ordinal)
    {
        "uv", "rustup", "bun", "deno", "volta", "mise", "gcloud", "ollama", "flutter", "pyenv-win",
        "chocolatey", "scoop", "github-release",
    };

    /// <summary>
    /// An executable directly inside a folder named Scripts is a generated launcher stub (pip and setuptools
    /// write one per console script, all with the same Python icon), never the program.
    /// </summary>
    internal static bool IsScriptsLauncher(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var folder = Path.GetFileName(Path.GetDirectoryName(path.Trim().Trim('"')));
        return string.Equals(folder, "Scripts", StringComparison.OrdinalIgnoreCase);
    }

    private IconSource? FindDriverToolIcon(string sourceId, string displayName)
    {
        var vendor = _driverTools.VendorFor(sourceId, displayName);
        if (vendor is null)
            return null;

        var executable = _driverTools.FindExecutable(vendor);
        if (executable is null && vendor.UninstallName is { } uninstallName)
        {
            // The Intel tool has no fixed install folder; its Uninstall entry is the only place it is named.
            var wanted = TextNormalization.AlphanumericLower(uninstallName);
            var app = _installedApps.Value.FirstOrDefault(a =>
                TextNormalization.AlphanumericLower(a.Name).Contains(wanted, StringComparison.Ordinal));

            if (app is not null && ParseIconValue(app.IconValue) is { } declared)
                return declared;

            executable = app is null ? null : MainExecutableIn(app.InstallLocation, app.Name);
        }

        return executable is not null && HasIconResource(executable, 0)
            ? new IconSource(executable, 0, IsImageFile: false)
            : null;
    }

    /// <summary>The shortcut's own icon location first, its target program second.</summary>
    private IconSource? FromStartMenu(string displayName)
    {
        if (_startMenu.Find(displayName) is not { } shortcut)
            return null;

        if (shortcut.IconPath is { } iconPath && IsLocalDrivePath(iconPath) && !IsScriptsLauncher(iconPath)
            && File.Exists(iconPath) && HasIconResource(iconPath, shortcut.IconIndex))
        {
            var isImage = IsImageExtension(iconPath);
            return new IconSource(iconPath, shortcut.IconIndex, isImage);
        }

        if (shortcut.TargetPath is { } target && IsLocalDrivePath(target) && !IsScriptsLauncher(target)
            && Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(target) && HasIconResource(target, 0))
        {
            return new IconSource(target, 0, IsImageFile: false);
        }

        return null;
    }

    /// <summary>
    /// A command-line tool's executable is named like the tool: the last part of its id ("astral-sh.uv" is
    /// uv) or the first word of its name. Only an executable that really carries an icon counts.
    /// </summary>
    private IconSource? FromPath(string itemId, string displayName)
    {
        foreach (var name in ExecutableNameCandidates(itemId, displayName))
        {
            foreach (var folder in _pathFolders.Value)
            {
                var candidate = Path.Combine(folder, name + ".exe");
                if (!IsScriptsLauncher(candidate) && File.Exists(candidate) && HasIconResource(candidate, 0))
                    return new IconSource(candidate, 0, IsImageFile: false);
            }
        }

        return null;
    }

    private static IEnumerable<string> ExecutableNameCandidates(string itemId, string displayName)
    {
        var fromId = itemId[(itemId.LastIndexOfAny(['.', '/', '\\']) + 1)..].Trim();
        if (IsFileNameWord(fromId))
            yield return fromId;

        var first = displayName.Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (IsFileNameWord(first) && !string.Equals(first, fromId, StringComparison.OrdinalIgnoreCase))
            yield return first;
    }

    private static bool IsFileNameWord(string value) =>
        value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static IReadOnlyList<string> ReadPathFolders() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => f.Trim('"'))
            .Where(f => f.Length > 0 && f.IndexOfAny(Path.GetInvalidPathChars()) < 0 && IsLocalDrivePath(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>True for a plain image file by extension; file names are case-insensitive on Windows.</summary>
    private static bool IsImageExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// False for an executable with no icon resource (Windows would draw its generic program icon) and
    /// for a file that is not there. Plain image files always count.
    /// </summary>
    internal static bool HasIconResource(string path, int index)
    {
        if (IsImageExtension(path))
            return File.Exists(path);

        try
        {
            // An index below zero is a resource id, which only exists when there is at least one icon.
            var count = ExtractIconEx(path, -1, null, null, 0);
            return index < 0 ? count > 0 : count > index;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            return false;
        }
    }

    /// <summary>
    /// True only for a path on a local or mapped drive ("C:\..."). A network path (\\host\share) is refused
    /// before any file access: checking it opens a connection with the user's credentials on every scan, just
    /// to draw an icon.
    /// </summary>
    internal static bool IsLocalDrivePath([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? path) =>
        !string.IsNullOrWhiteSpace(path) && UriLauncher.IsDriveLetterPath(path.Trim());

    /// <summary>An icon straight from an executable (or image) path, when the path is real and on a local drive.</summary>
    internal static IconSource? IconSourceFromExecutable(string? path)
    {
        if (!IsLocalDrivePath(path) || IsScriptsLauncher(path) || !File.Exists(path) || !HasIconResource(path, 0))
        {
            return null;
        }

        var isImage = IsImageExtension(path);
        return new IconSource(path, 0, isImage);
    }

    /// <summary>
    /// Handles the "C:\path\app.exe,3" form that DisplayIcon commonly takes. A file with no icon at that
    /// index gives null like every other branch, so the caller moves on instead of caching Windows'
    /// generic program icon.
    /// </summary>
    internal static IconSource? ParseIconValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var text = value.Trim().Trim('"');
        var index = 0;

        var comma = text.LastIndexOf(',');
        if (comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), out var parsed))
        {
            index = parsed;
            text = text[..comma].Trim().Trim('"');
        }

        if (!IsLocalDrivePath(text) || IsScriptsLauncher(text) || !File.Exists(text) || !HasIconResource(text, index))
            return null;

        var isImage = IsImageExtension(text);
        return new IconSource(text, index, isImage);
    }

    /// <summary>
    /// The main executable of an installed app, when its Uninstall entry names an install directory
    /// but no icon. Picks by name first, then by size: the main binary is reliably the largest.
    /// </summary>
    private static string? MainExecutableIn(string? installLocation, string displayName)
    {
        if (!IsLocalDrivePath(installLocation) || !Directory.Exists(installLocation))
            return null;

        try
        {
            var executables = new DirectoryInfo(installLocation)
                .EnumerateFiles("*.exe", SearchOption.TopDirectoryOnly)
                .Where(f => !NotTheApplication.Any(n =>
                    f.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase)) && !IsScriptsLauncher(f.FullName))
                .ToList();

            if (executables.Count == 0)
                return null;

            var wanted = TextNormalization.AlphanumericLower(displayName);

            var byName = executables.FirstOrDefault(f =>
            {
                var stem = TextNormalization.AlphanumericLower(Path.GetFileNameWithoutExtension(f.Name));
                return stem.Length >= 3 && (wanted.Contains(stem) || stem.Contains(wanted));
            });

            return (byName ?? executables.MaxBy(f => f.Length))?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Steam keeps a per-game icon in its own cache; nothing else on the machine knows about it.</summary>
    private static IconSource? SteamGameIcon(string appId)
    {
        var steamPath = SteamSource.FindSteamPath();
        if (steamPath is null || !appId.All(char.IsDigit))
            return null;

        var cache = Path.Combine(steamPath, "appcache", "librarycache");

        try
        {
            // Older layout: <appid>_icon.jpg; newer layout: a folder per app id.
            var flat = Path.Combine(cache, $"{appId}_icon.jpg");
            if (File.Exists(flat))
                return new IconSource(flat, 0, IsImageFile: true);

            var folder = Path.Combine(cache, appId);
            if (!Directory.Exists(folder))
                return null;

            var file = new DirectoryInfo(folder)
                .EnumerateFiles("*icon*")
                .FirstOrDefault(f => f.Extension is ".jpg" or ".png");

            return file is null ? null : new IconSource(file.FullName, 0, IsImageFile: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Exact name first, then prefix, then a plain substring. Registry names are usually
    /// vendor-prefixed ("Mozilla Firefox 130.0 (x64 de)") while package ids are the bare product.
    /// </summary>
    private InstalledApp? MatchInstalledApp(string displayName)
    {
        displayName = CleanName(displayName);
        if (displayName.Length == 0)
            return null;

        var apps = _installedApps.Value;

        var exact = apps.FirstOrDefault(a => string.Equals(a.Name, displayName, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;

        return Best(apps, displayName, prefixOnly: true) ?? Best(apps, displayName, prefixOnly: false);
    }

    /// <summary>
    /// The name without trailing bracketed notes such as "(remove only)" or "(x64 de)": an uninstaller entry
    /// and the row for the same product rarely agree on them. Kept as is when nothing else would be left.
    /// </summary>
    internal static string CleanName(string name)
    {
        var text = name.Trim();
        while (text.EndsWith(')'))
        {
            var open = text.LastIndexOf('(');
            if (open <= 0)
                break;

            text = text[..open].TrimEnd();
        }

        return text.Length == 0 ? name.Trim() : text;
    }

    private static InstalledApp? Best(IReadOnlyList<InstalledApp> apps, string displayName, bool prefixOnly) =>
        apps.Where(a => IsPartialMatch(a.Name, displayName, prefixOnly))
            .OrderByDescending(a => a.Name.Length)
            .FirstOrDefault();

    internal static bool IsPartialMatch(string candidate, string displayName, bool prefixOnly)
    {
        if (Math.Min(candidate.Length, displayName.Length) < MinimumPartialMatchLength)
            return false;

        if (candidate.StartsWith(displayName, StringComparison.OrdinalIgnoreCase) ||
            displayName.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !prefixOnly &&
               (candidate.Contains(displayName, StringComparison.OrdinalIgnoreCase) ||
                displayName.Contains(candidate, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every entry is kept, with or without an icon: the install directory is a second chance.</summary>
    private static List<InstalledApp> ReadInstalledApps()
    {
        var apps = new List<InstalledApp>();
        var registry = WindowsRegistryView.Instance;

        // The shared list of uninstall roots, so the icon lookup sees the same programs as every other registry
        // walk in the app. An unreadable hive is one fewer source of icons, never an exception.
        foreach (var root in WindowsRegistryRoots.Uninstall)
        {
            foreach (var subKeyName in registry.SubKeyNames(root))
            {
                var entry = $@"{root}\{subKeyName}";
                if (registry.Value(entry, "DisplayName") is not { } name || string.IsNullOrWhiteSpace(name))
                    continue;

                apps.Add(new InstalledApp(
                    CleanName(name),
                    registry.Value(entry, "DisplayIcon"),
                    registry.Value(entry, "InstallLocation")));
            }
        }

        return apps;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, int count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>
    /// ExtractIconEx rather than ExtractAssociatedIcon: it honours the index in "app.exe,3" and reads icon and
    /// library files, which DisplayIcon points at as often as at an executable.
    /// </summary>
    private static BitmapSource? ExtractIconBitmap(IconSource source)
    {
        var large = new IntPtr[1];

        try
        {
            if (ExtractIconEx(source.Path, source.Index, large, null, 1) <= 0 || large[0] == IntPtr.Zero)
                return FromAssociatedIcon(source.Path);

            try
            {
                var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                    large[0], System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                return bitmap;
            }
            finally
            {
                DestroyIcon(large[0]);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or ExternalException)
        {
            return null;
        }
    }

    private static BitmapSource? FromAssociatedIcon(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null)
                return null;

            var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or ExternalException)
        {
            return null;
        }
    }

    internal static BitmapSource? LoadImageFile(string path)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 64;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            // The image belongs to the app being shown, not to us: no icon, never a delete.
            return null;
        }
    }

    /// <summary>
    /// A cached file written more than <see cref="MaxCacheAgeDays"/> ago counts as a miss and is written anew by
    /// the caller. The access time cannot decide this: every hit refreshes it, so an app that changed its icon
    /// would keep the old one for as long as its row keeps appearing.
    /// </summary>
    internal static BitmapSource? TryLoadFromDisk(string path)
    {
        if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-MaxCacheAgeDays))
            return null;

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();

            TrySetLastAccess(path);
            return bitmap;
        }
        catch (Exception ex) when (ex is NotSupportedException or FormatException)
        {
            // Our own cache file, but not a decodable image (truncated write, disk damage). Dropping it lets the
            // next lookup re-resolve the icon instead of failing on the same bytes forever.
            FileDeletion.TryDelete(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Only feeds the age-based cleanup, so failing to stamp it is not worth reporting.</summary>
    private static void TrySetLastAccess(string path)
    {
        try
        {
            File.SetLastAccessTime(path, DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort housekeeping only.
        }
    }

    /// <summary>
    /// Written beside the target and moved into place: encoding a PNG straight into the cache path would
    /// leave a partial file that another row asking for the same icon could load and cache in memory for the
    /// rest of the session. A move is atomic enough that a reader sees either the old file or the complete
    /// new one.
    /// </summary>
    private static void SaveToDisk(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        AtomicFile.Write(path, encoder.Save);
    }

    /// <summary>Runs from the constructor and periodically from a write (see
    /// <see cref="CleanupEveryNWrites"/>), so it must not throw whatever the cache directory looks like, and
    /// must tolerate running concurrently with itself (TryDelete swallows an already-gone file).</summary>
    private void CleanupCache()
    {
        try
        {
            var directory = new DirectoryInfo(AppPaths.IconCacheDirectory);
            var cutoff = DateTime.Now.AddDays(-MaxCacheAgeDays);

            foreach (var file in FilesOlderThan(directory.GetFiles("*.png"), cutoff))
                TryDelete(file);

            foreach (var file in FilesOverByteBudget(directory.GetFiles("*.png"), MaxCacheBytes))
                TryDelete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _logging.Warn($"Icon cache cleanup failed: {ex.Message}");
        }
    }

    /// <summary>Pure selection logic, split out so the disk-cap eviction order can be unit-tested without
    /// touching the real cache directory.</summary>
    internal static IEnumerable<FileInfo> FilesOlderThan(IEnumerable<FileInfo> files, DateTime cutoff) =>
        files.Where(f => f.LastAccessTime < cutoff);

    /// <summary>Oldest-accessed first, until the running total (starting from ALL files, not just the
    /// ones returned) is back under <paramref name="maxBytes"/>: a soft LRU-by-access-time bound.</summary>
    internal static IEnumerable<FileInfo> FilesOverByteBudget(IEnumerable<FileInfo> files, long maxBytes)
    {
        var ordered = files.OrderBy(f => f.LastAccessTime).ToList();
        var totalBytes = ordered.Sum(f => f.Length);

        foreach (var file in ordered)
        {
            if (totalBytes <= maxBytes)
                yield break;
            totalBytes -= file.Length;
            yield return file;
        }
    }

    /// <summary>One file we may not delete must not abort the whole sweep.</summary>
    private static void TryDelete(FileInfo file) => FileDeletion.TryDelete(file.FullName);

    /// <summary>The file name (without extension) the icon for one row is cached under.</summary>
    /// <summary>
    /// A readable prefix for anyone looking in the folder, then a hash of the exact ids: two ids that differ only
    /// in a character a file name cannot hold ("bucket/app", "bucket_app") get different files, and a very long
    /// id stays a short path.
    /// </summary>
    internal static string CacheKey(string sourceId, string itemId)
    {
        var readable = SanitizeKey(itemId);
        if (readable.Length > MaxReadableKeyChars)
            readable = readable[..MaxReadableKeyChars];

        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{sourceId}\0{itemId}")));

        return $"{CacheKeyVersion}_{SanitizeKey(sourceId)}_{readable}_{hash[..12]}".ToLowerInvariant();
    }

    private const int MaxReadableKeyChars = 40;

    private static string SanitizeKey(string key)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = key.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }
}
