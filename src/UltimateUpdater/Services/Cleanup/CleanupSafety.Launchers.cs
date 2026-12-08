using System.IO;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupSafety
{
    [GeneratedRegex("^webcache(_[0-9]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EpicWebCacheName();

    /// <summary>
    /// The one place a folder named "webcache" counts as a cache: the Epic Games launcher's embedded browser
    /// keeps its web cache in <c>%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache</c> (or <c>webcache_&lt;build&gt;</c>),
    /// which the general rule would refuse twice, once because of the Windows "WebCache" history database and once
    /// because the numbered name does not end in "cache". Pinned to the exact parent folder and the exact name
    /// shape, so no other "webcache" folder anywhere is affected. Only the name test is relaxed: the protected
    /// folders, the link checks and every other rule of the gate still apply to such a path.
    /// </summary>
    internal static bool IsEpicWebCache(string fullPath, string localAppData)
    {
        if (string.IsNullOrWhiteSpace(localAppData) || string.IsNullOrWhiteSpace(fullPath))
            return false;

        try
        {
            var saved = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(Path.Combine(localAppData, "EpicGamesLauncher", "Saved"))) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(saved, StringComparison.OrdinalIgnoreCase))
                return false;

            var first = fullPath[saved.Length..].Split(Path.DirectorySeparatorChar)[0];
            return EpicWebCacheName().IsMatch(first);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Test seam for the local application-data folder the Epic rule is pinned to. Per async flow; null
    /// reads the signed-in user's own.</summary>
    internal static readonly AsyncLocal<string?> LocalAppDataForTest = new();

    private static bool IsEpicWebCache(string fullPath) =>
        IsEpicWebCache(fullPath, LocalAppDataForTest.Value ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
}
