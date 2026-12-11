using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>The kinds of browser data a row can clean, each one switched on by the user on its own.</summary>
public enum BrowserDataKind
{
    Cache,
    History,
    Cookies,
    Sessions,
    FormData,
}

/// <summary>How a browser lays out its profile: decides which relative files belong to which data kind.</summary>
public enum BrowserFamily
{
    Chromium,
    Firefox,
}

/// <summary>The two folders every browser path must lie under: the signed-in user's own Local and Roaming
/// application data. Passed in so a test can use a temporary tree; <see cref="Current"/> is the real one.</summary>
public sealed record BrowserRoots(string LocalAppData, string AppData)
{
    public static BrowserRoots Current() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
}

/// <summary>
/// The one gate every browser delete passes. Browser data is the only user data the cleanup touches, so the
/// rule is an exact list: a path is allowed only when it equals a profile folder plus one of the relative
/// entries spelled out below for that browser family and data kind. Passwords, bookmarks, extensions and
/// settings are not on any list, and a second, independent list of those names refuses them even if a
/// future edit ever put one of them on an allow list by mistake.
/// </summary>
public static class BrowserDataSafety
{
    /// <summary>One allowed spot below a profile folder: a single file, or a folder that is emptied.</summary>
    public sealed record Entry(string Relative, bool IsFolder);

    private static readonly Entry[] ChromiumCache =
    [
        new(@"Cache\Cache_Data", true), new("Code Cache", true), new("GPUCache", true),
        new(@"Service Worker\CacheStorage", true), new("DawnCache", true), new("GrShaderCache", true),
    ];

    private static readonly Entry[] ChromiumHistory =
    [
        new("History", false), new("History-journal", false), new("Visited Links", false),
        new("Top Sites", false), new("Top Sites-journal", false),
    ];

    private static readonly Entry[] ChromiumCookies =
        [new(@"Network\Cookies", false), new(@"Network\Cookies-journal", false)];

    private static readonly Entry[] ChromiumSessions =
    [
        new("Sessions", true), new("Current Session", false), new("Last Session", false),
        new("Current Tabs", false), new("Last Tabs", false),
    ];

    // Chromium keeps form suggestions in the same "Web Data" database as saved cards, addresses, search engines and
    // the sign-in token service, and clearing single tables would mean opening that database: no form data row.
    private static readonly Entry[] ChromiumFormData = [];

    private static readonly Entry[] FirefoxCache = [new("cache2", true)];

    // A SQLite file goes together with its write-ahead log and shared-memory siblings: a leftover -wal beside a fresh
    // database is replayed into it (the deleted rows come back) or makes Firefox call the database corrupt.
    private static readonly Entry[] FirefoxCookies =
        [new("cookies.sqlite", false), new("cookies.sqlite-wal", false), new("cookies.sqlite-shm", false)];

    private static readonly Entry[] FirefoxSessions =
        [new("sessionstore.jsonlz4", false), new("sessionstore-backups", true)];

    private static readonly Entry[] FirefoxFormData =
        [new("formhistory.sqlite", false), new("formhistory.sqlite-wal", false), new("formhistory.sqlite-shm", false)];

    /// <summary>Names that are never browser data to delete, whatever a list says. Compared with the last
    /// segment of the path and with every folder segment below the profile folder.</summary>
    private static readonly string[] NeverNames =
    [
        "Login Data", "Login Data For Account", "logins.json", "logins-backup.json", "key4.db", "key3.db",
        "Bookmarks", "Bookmarks.bak", "places.sqlite", "Favicons", "Extensions", "Local State", "Preferences",
        "Secure Preferences", "extensions", "prefs.js", "user.js", "Local Storage", "IndexedDB",
        "Web Data", "Web Data-journal",
    ];

    /// <summary>The allowed entries of one data kind for one browser family. Firefox offers no history: its
    /// history database also holds the bookmarks.</summary>
    public static IReadOnlyList<Entry> EntriesFor(BrowserFamily family, BrowserDataKind kind) =>
        family == BrowserFamily.Chromium
            ? kind switch
            {
                BrowserDataKind.Cache => ChromiumCache,
                BrowserDataKind.History => ChromiumHistory,
                BrowserDataKind.Cookies => ChromiumCookies,
                BrowserDataKind.Sessions => ChromiumSessions,
                BrowserDataKind.FormData => ChromiumFormData,
                _ => [],
            }
            : kind switch
            {
                BrowserDataKind.Cache => FirefoxCache,
                BrowserDataKind.Cookies => FirefoxCookies,
                BrowserDataKind.Sessions => FirefoxSessions,
                BrowserDataKind.FormData => FirefoxFormData,
                _ => [],
            };

    /// <summary>True when the browser family offers this data kind at all.</summary>
    public static bool IsOffered(BrowserFamily family, BrowserDataKind kind) => EntriesFor(family, kind).Count > 0;

    /// <summary>
    /// True when <paramref name="fullPath"/> is, after normalising, exactly <paramref name="profileRoot"/>
    /// plus an allowed entry of <paramref name="kind"/> (case-insensitive), the profile folder lies strictly
    /// below the own Local or Roaming application data, and neither leads through a link. A null
    /// <paramref name="family"/> accepts the entries of either family.
    /// </summary>
    public static bool IsAllowed(
        string? fullPath, BrowserDataKind kind, string? profileRoot, BrowserFamily? family = null,
        BrowserRoots? roots = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(profileRoot)
                || !Path.IsPathFullyQualified(fullPath) || !Path.IsPathFullyQualified(profileRoot))
            {
                return false;
            }

            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot));
            if (!IsUnderOwnAppData(root, roots ?? BrowserRoots.Current()))
                return false;

            if (!MatchesAllowedEntry(path, root, kind, family))
                return false;

            // A Windows path ends the same whether it was spelled with 8.3 names or not; the allow-list is
            // spelled out, so a short-name alias of a "never" file cannot get this far.
            return CleanupSafety.IsLocalPathWithoutLinks(path) && !IsReparsePoint(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>True when the profile folder itself is acceptable as the base of browser deletes: strictly
    /// below the own application data, local, and no link on its way.</summary>
    public static bool IsAllowedProfileRoot(string? profileRoot, BrowserRoots? roots = null)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(profileRoot)
                && Path.IsPathFullyQualified(profileRoot)
                && IsUnderOwnAppData(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot)), roots ?? BrowserRoots.Current())
                && CleanupSafety.IsLocalPathWithoutLinks(profileRoot)
                && !IsReparsePoint(profileRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool MatchesAllowedEntry(string path, string root, BrowserDataKind kind, BrowserFamily? family)
    {
        BrowserFamily[] families = family is { } one ? [one] : [BrowserFamily.Chromium, BrowserFamily.Firefox];
        foreach (var candidateFamily in families)
        {
            foreach (var entry in EntriesFor(candidateFamily, kind))
            {
                if (!string.Equals(path, Path.Combine(root, entry.Relative), StringComparison.OrdinalIgnoreCase))
                    continue;

                // Defence in depth: no allowed entry may ever carry one of the protected names.
                var segments = entry.Relative.Split('\\');
                return !segments.Any(s => NeverNames.Contains(s, StringComparer.OrdinalIgnoreCase));
            }
        }

        return false;
    }

    /// <summary>True for a path of the never-delete list (by its last segment), for tests and callers that
    /// want to say why a name is refused.</summary>
    public static bool IsProtectedName(string? path) =>
        !string.IsNullOrEmpty(path)
        && NeverNames.Contains(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), StringComparer.OrdinalIgnoreCase);

    private static bool IsUnderOwnAppData(string root, BrowserRoots roots) =>
        IsStrictlyUnder(root, roots.LocalAppData) || IsStrictlyUnder(root, roots.AppData);

    private static bool IsStrictlyUnder(string path, string parent)
    {
        if (string.IsNullOrWhiteSpace(parent))
            return false;

        var normalizedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        return path.StartsWith(normalizedParent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Not there is fine for a check of the spelling; the delete re-checks the opened object.
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
