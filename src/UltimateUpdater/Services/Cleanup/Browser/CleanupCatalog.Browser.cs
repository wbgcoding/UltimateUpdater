namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupCatalog
{
    /// <summary>Test seam for the installed browsers (the real lookup reads the signed-in user's profile
    /// folders). Per async flow; null reads the machine.</summary>
    internal static readonly AsyncLocal<IReadOnlyList<InstalledBrowser>?> BrowsersForTest = new();

    /// <summary>
    /// One row per installed browser and data kind, id <c>browser:&lt;browser&gt;:&lt;kind&gt;</c>. Every row is off
    /// by default and never part of a built-in profile; the two caches are the only green ones, history,
    /// downloads, cookies, sessions and form entries are yellow. A kind a browser family does not offer (Firefox history) gets no
    /// row. None of them needs administrator rights: the elevated worker never resolves one.
    /// </summary>
    internal static IReadOnlyList<CleanupTarget> BrowserTargets() =>
        BrowserTargets(BrowsersForTest.Value ?? BrowserCleanupDiscovery.Discover());

    internal static IReadOnlyList<CleanupTarget> BrowserTargets(IEnumerable<InstalledBrowser> browsers)
    {
        var targets = new List<CleanupTarget>();
        foreach (var browser in browsers)
        {
            foreach (var kind in Enum.GetValues<BrowserDataKind>())
            {
                if (!BrowserDataSafety.IsOffered(browser.Family, kind))
                    continue;

                var (title, description, consequence) = TextKeys(kind);
                targets.Add(new CleanupTarget(
                    $"browser:{browser.Id}:{kind.ToString().ToLowerInvariant()}", title, description,
                    CleanupKind.BrowserData, DefaultEnabled: false,
                    RiskLevel: kind is BrowserDataKind.Cache or BrowserDataKind.WebsiteCache
                        ? CleanupRiskLevel.Safe
                        : CleanupRiskLevel.Considered,
                    ConsequenceKey: consequence, NeedsElevation: false)
                {
                    TitleArguments = [browser.DisplayName],
                    Browser = new BrowserDataSpec(browser, kind),
                });
            }
        }

        return targets;
    }

    /// <summary>The title, description and consequence text keys of a browser data kind, spelled out so every
    /// key stays findable in the source.</summary>
    private static (string Title, string Description, string Consequence) TextKeys(BrowserDataKind kind) => kind switch
    {
        BrowserDataKind.Cache => ("CleanupBrowserCache", "CleanupBrowserCacheDesc", "CleanupBrowserCacheConsequence"),
        BrowserDataKind.WebsiteCache => ("CleanupBrowserWebsiteCache", "CleanupBrowserWebsiteCacheDesc", "CleanupBrowserWebsiteCacheConsequence"),
        BrowserDataKind.Downloads => ("CleanupBrowserDownloads", "CleanupBrowserDownloadsDesc", "CleanupBrowserDownloadsConsequence"),
        BrowserDataKind.History => ("CleanupBrowserHistory", "CleanupBrowserHistoryDesc", "CleanupBrowserHistoryConsequence"),
        BrowserDataKind.Cookies => ("CleanupBrowserCookies", "CleanupBrowserCookiesDesc", "CleanupBrowserCookiesConsequence"),
        BrowserDataKind.Sessions => ("CleanupBrowserSessions", "CleanupBrowserSessionsDesc", "CleanupBrowserSessionsConsequence"),
        BrowserDataKind.FormData => ("CleanupBrowserFormData", "CleanupBrowserFormDataDesc", "CleanupBrowserFormDataConsequence"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
