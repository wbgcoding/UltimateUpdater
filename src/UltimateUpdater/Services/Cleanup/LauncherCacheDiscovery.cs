using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>Where the launchers keep their data on this machine: the signed-in user's two profile folders and
/// the Steam install folder as Steam itself registered it. Injectable so a test uses a fake tree.</summary>
internal sealed record LauncherRoots(string? SteamPath, string LocalAppData, string AppData)
{
    /// <summary>This user's real folders; the Steam folder comes from <c>HKCU\Software\Valve\Steam</c>.</summary>
    public static LauncherRoots FromMachine() => new(
        ReadSteamPath(),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    private static string? ReadSteamPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("SteamPath") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>
/// The cache folders of the game launchers (Steam, Epic, Battle.net, EA), found by name and position, never
/// by a scan. Only a folder that is itself a cache is offered: Steam's web and shader caches, Epic's web
/// caches, Battle.net's and EA's cache folders. Installed games, downloads in progress, workshop content and
/// save folders are never named here. Every candidate is a local path with no link on the way and must also
/// pass <see cref="CleanupSafety.IsSafeToEmpty(string)"/>; one that does not is left out and logged once.
/// </summary>
internal static partial class LauncherCacheDiscovery
{
    /// <summary>A launcher's own file is never read past this size: a library list is a few kilobytes.</summary>
    private const long MaxLibraryListBytes = 1024 * 1024;

    [GeneratedRegex("\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PathValue();

    /// <summary>The cache folders on this machine, absolute and existing, without duplicates.</summary>
    public static IReadOnlyList<string> Discover(Action<string>? log = null) =>
        Discover(LauncherRoots.FromMachine(), log);

    internal static IReadOnlyList<string> Discover(LauncherRoots roots, Action<string>? log = null)
    {
        var offered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Offer(string candidate)
        {
            string full;
            try
            {
                full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return;
            }

            if (!seen.Add(full) || !Directory.Exists(full))
                return;

            if (!CleanupSafety.IsLocalPathWithoutLinks(full))
            {
                log?.Invoke($"Launcher cache left out, it leads through a link or is not local: {full}");
                return;
            }

            if (!CleanupSafety.IsSafeToEmpty(full, out var reason))
            {
                log?.Invoke($"Launcher cache left out, {reason}: {full}");
                return;
            }

            offered.Add(full);
        }

        foreach (var candidate in SteamCandidates(roots.SteamPath, log))
            Offer(candidate);

        // Epic keeps one web cache folder per embedded browser build ("webcache", "webcache_4430", ...).
        var epicSaved = Path.Combine(roots.LocalAppData, "EpicGamesLauncher", "Saved");
        foreach (var folder in EnumerateChildren(epicSaved, "webcache*"))
            Offer(folder);

        Offer(Path.Combine(roots.LocalAppData, "Battle.net", "Cache"));
        Offer(Path.Combine(roots.AppData, "Battle.net", "Cache"));
        Offer(Path.Combine(roots.LocalAppData, "Electronic Arts", "EA Desktop", "cache"));
        return offered;
    }

    private static IEnumerable<string> SteamCandidates(string? steamPath, Action<string>? log)
    {
        var steam = LocalFolder(steamPath);
        if (steam is null)
            yield break;

        yield return Path.Combine(steam, "appcache", "httpcache");
        yield return Path.Combine(steam, "htmlcache");

        // The install folder is a library too; the others are named in libraryfolders.vdf.
        var libraries = new List<string> { steam };
        libraries.AddRange(ReadLibraryPaths(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), log));
        foreach (var library in libraries)
            yield return Path.Combine(library, "steamapps", "shadercache");
    }

    /// <summary>The "path" values of the library list. Nothing else in the file is read; a value that is not a
    /// local folder without links (a network share, a link) is dropped.</summary>
    internal static IReadOnlyList<string> ReadLibraryPaths(string vdfPath, Action<string>? log = null)
    {
        string text;
        try
        {
            var info = new FileInfo(vdfPath);
            if (!info.Exists || info.Length > MaxLibraryListBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return [];

            text = File.ReadAllText(vdfPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var libraries = new List<string>();
        foreach (Match match in PathValue().Matches(text))
        {
            var raw = match.Groups[1].Value.Replace(@"\\", @"\", StringComparison.Ordinal);
            var library = LocalFolder(raw);
            if (library is null)
            {
                log?.Invoke($"Steam library left out, it is not a local folder without links: {raw}");
                continue;
            }

            libraries.Add(library);
        }

        return libraries;
    }

    /// <summary>The full path of an existing local folder with no link on the way, else null.</summary>
    private static string? LocalFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            var full = Path.GetFullPath(path.Replace('/', '\\'));
            // The spelling and drive-type check comes first: it never touches the network, Directory.Exists could.
            return CleanupSafety.IsLocalPathWithoutLinks(full) && Directory.Exists(full)
                ? Path.TrimEndingDirectorySeparator(full)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateChildren(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder)
                ? Directory.EnumerateDirectories(folder, pattern).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
