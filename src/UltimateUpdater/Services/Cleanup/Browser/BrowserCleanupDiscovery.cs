using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>One profile of an installed browser. <paramref name="DataRoot"/> holds history, cookies, sessions
/// and form data; <paramref name="CacheRoot"/> is where its caches live (the same folder for the Chromium
/// family, a separate local folder for Firefox, null when there is none).</summary>
public sealed record BrowserProfile(string Name, string DataRoot, string? CacheRoot);

/// <summary>An installed browser and the profiles found for it. <paramref name="ProcessNames"/> are the
/// executable names (without <c>.exe</c>) whose presence means the browser is open.</summary>
public sealed record InstalledBrowser(
    string Id, string DisplayName, BrowserFamily Family, IReadOnlyList<string> ProcessNames,
    IReadOnlyList<BrowserProfile> Profiles);

/// <summary>What one browser row cleans: one data kind of one browser.</summary>
public sealed record BrowserDataSpec(InstalledBrowser Browser, BrowserDataKind Kind);

/// <summary>
/// Finds the browsers of the signed-in user and their profiles, by known folders only. A browser counts as
/// installed when its data folder exists and holds at least one profile. Nothing here reads a profile's
/// content; it only looks at folder names and the Firefox profile list, and every folder it reports has passed
/// <see cref="BrowserDataSafety.IsAllowedProfileRoot"/>.
/// </summary>
public static partial class BrowserCleanupDiscovery
{
    private sealed record ChromiumBrowser(
        string Id, string DisplayName, string[] ProcessNames, bool RootIsRoaming, string RelativeRoot,
        bool RootIsProfile = false, string? RelativeLocalCache = null);

    private static readonly ChromiumBrowser[] ChromiumBrowsers =
    [
        new("edge", "Microsoft Edge", ["msedge"], false, @"Microsoft\Edge\User Data"),
        new("chrome", "Google Chrome", ["chrome"], false, @"Google\Chrome\User Data"),
        new("brave", "Brave", ["brave"], false, @"BraveSoftware\Brave-Browser\User Data"),
        new("vivaldi", "Vivaldi", ["vivaldi"], false, @"Vivaldi\User Data"),
        new("opera", "Opera", ["opera"], true, @"Opera Software\Opera Stable", RootIsProfile: true,
            RelativeLocalCache: @"Opera Software\Opera Stable"),
        new("operagx", "Opera GX", ["opera"], true, @"Opera Software\Opera GX Stable", RootIsProfile: true,
            RelativeLocalCache: @"Opera Software\Opera GX Stable"),
    ];

    [GeneratedRegex(@"^(Default|Profile \d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProfileFolderName();

    /// <summary>Every installed browser with at least one profile, in a fixed order.</summary>
    public static IReadOnlyList<InstalledBrowser> Discover(BrowserRoots? roots = null)
    {
        roots ??= BrowserRoots.Current();
        var found = new List<InstalledBrowser>();
        foreach (var browser in ChromiumBrowsers)
        {
            if (DiscoverChromium(browser, roots) is { } installed)
                found.Add(installed);
        }

        if (DiscoverFirefox(roots) is { } firefox)
            found.Add(firefox);

        return found;
    }

    private static InstalledBrowser? DiscoverChromium(ChromiumBrowser browser, BrowserRoots roots)
    {
        var root = Path.Combine(browser.RootIsRoaming ? roots.AppData : roots.LocalAppData, browser.RelativeRoot);
        if (!SafeDirectoryExists(root) || !BrowserDataSafety.IsAllowedProfileRoot(root, roots))
            return null;

        var profiles = new List<BrowserProfile>();
        if (browser.RootIsProfile)
        {
            if (File.Exists(Path.Combine(root, "Preferences")))
            {
                // Opera keeps its caches under Local, beside the roaming profile folder.
                var local = Path.Combine(roots.LocalAppData, browser.RelativeLocalCache!);
                var cache = SafeDirectoryExists(local) && BrowserDataSafety.IsAllowedProfileRoot(local, roots)
                    ? local
                    : root;
                profiles.Add(new BrowserProfile("Default", root, cache));
            }
        }
        else
        {
            foreach (var directory in SafeSubdirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(directory);
                if (!ProfileFolderName().IsMatch(name)
                    || !File.Exists(Path.Combine(directory, "Preferences"))
                    || !BrowserDataSafety.IsAllowedProfileRoot(directory, roots))
                {
                    continue;
                }

                profiles.Add(new BrowserProfile(name, directory, directory));
            }
        }

        return profiles.Count == 0
            ? null
            : new InstalledBrowser(browser.Id, browser.DisplayName, BrowserFamily.Chromium, browser.ProcessNames, profiles);
    }

    private static InstalledBrowser? DiscoverFirefox(BrowserRoots roots)
    {
        var firefoxRoot = Path.Combine(roots.AppData, "Mozilla", "Firefox");
        var ini = Path.Combine(firefoxRoot, "profiles.ini");
        if (!File.Exists(ini) || !BrowserDataSafety.IsAllowedProfileRoot(firefoxRoot, roots))
            return null;

        string[] lines;
        try
        {
            lines = File.ReadAllLines(ini);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var profiles = new List<BrowserProfile>();
        foreach (var section in ReadProfileSections(lines))
        {
            if (ResolveFirefoxProfile(section, firefoxRoot, roots) is { } profile
                && profiles.All(p => !string.Equals(p.DataRoot, profile.DataRoot, StringComparison.OrdinalIgnoreCase)))
            {
                profiles.Add(profile);
            }
        }

        return profiles.Count == 0
            ? null
            : new InstalledBrowser("firefox", "Firefox", BrowserFamily.Firefox, ["firefox"], profiles);
    }

    private sealed record IniProfile(string? Name, string? Path, bool IsRelative);

    /// <summary>The <c>[ProfileN]</c> sections of a Firefox <c>profiles.ini</c>; every other section (installs,
    /// general settings) is ignored.</summary>
    private static IEnumerable<IniProfile> ReadProfileSections(string[] lines)
    {
        var inProfile = false;
        string? name = null, path = null;
        var isRelative = true;
        var any = false;

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                if (inProfile && any)
                    yield return new IniProfile(name, path, isRelative);

                inProfile = line.StartsWith("[Profile", StringComparison.OrdinalIgnoreCase) && line.EndsWith(']');
                name = null;
                path = null;
                isRelative = true;
                any = inProfile;
                continue;
            }

            if (!inProfile)
                continue;

            var split = line.IndexOf('=');
            if (split <= 0)
                continue;

            var key = line[..split].Trim();
            var value = line[(split + 1)..].Trim();
            if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                name = value;
            else if (key.Equals("Path", StringComparison.OrdinalIgnoreCase))
                path = value;
            else if (key.Equals("IsRelative", StringComparison.OrdinalIgnoreCase))
                isRelative = value != "0";
        }

        if (inProfile && any)
            yield return new IniProfile(name, path, isRelative);
    }

    private static BrowserProfile? ResolveFirefoxProfile(IniProfile section, string firefoxRoot, BrowserRoots roots)
    {
        if (string.IsNullOrWhiteSpace(section.Path))
            return null;

        try
        {
            var spelled = section.Path.Replace('/', Path.DirectorySeparatorChar);
            var resolved = section.IsRelative ? Path.Combine(firefoxRoot, spelled) : spelled;
            if (!Path.IsPathFullyQualified(resolved))
                return null;

            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(resolved));

            // Relative or absolute, a profile counts only below Firefox's own roaming folder: a ".." or an
            // absolute path elsewhere (another user, a share, a system folder) is refused.
            var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(firefoxRoot)) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !SafeDirectoryExists(full)
                || !BrowserDataSafety.IsAllowedProfileRoot(full, roots))
            {
                return null;
            }

            var leaf = Path.GetFileName(full);
            var local = Path.Combine(roots.LocalAppData, "Mozilla", "Firefox", "Profiles", leaf);
            var cache = SafeDirectoryExists(local) && BrowserDataSafety.IsAllowedProfileRoot(local, roots) ? local : null;
            return new BrowserProfile(string.IsNullOrWhiteSpace(section.Name) ? leaf : section.Name, full, cache);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool SafeDirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IEnumerable<string> SafeSubdirectories(string path)
    {
        try
        {
            return Directory.GetDirectories(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>Whether a browser is open right now, by its executable name. A browser that runs keeps its files
/// locked and rewrites them on exit, so a clean never starts then (and never kills it).</summary>
public static class BrowserProcessProbe
{
    /// <summary>True when a process of any of these names (no extension) is running for any user.</summary>
    public static bool IsRunning(IReadOnlyList<string> processNames)
    {
        foreach (var name in processNames)
        {
            Process[] found;
            try
            {
                found = Process.GetProcessesByName(name);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Cannot tell: the safe answer is "open".
                return true;
            }

            var running = found.Length > 0;
            foreach (var process in found)
                process.Dispose();

            if (running)
                return true;
        }

        return false;
    }
}
