namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupCatalog
{
    /// <summary>Test seam for the launcher folders (the real lookup reads the registry and the profile folders).
    /// Per async flow; null reads the machine.</summary>
    internal static readonly AsyncLocal<LauncherRoots?> LauncherRootsForTest = new();

    /// <summary>
    /// The caches of the game launchers as one safe row, on by default: a launcher rebuilds them on demand and the
    /// only cost is a slightly slower first start of a game. The folders are found by
    /// <see cref="LauncherCacheDiscovery"/>, never a game, a download or a save folder.
    /// </summary>
    private static IReadOnlyList<CleanupTarget> LauncherTargets(Action<string>? logWarning) =>
    [
        new CleanupTarget("launcher-caches", "CleanupLauncherCaches", "CleanupLauncherCachesDesc",
            CleanupKind.Directories, DefaultEnabled: true,
            RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupLauncherCachesConsequence")
        {
            MinFileAge = CacheMinFileAge,
            Directories = Distinct(LauncherCacheDiscovery.Discover(LauncherRootsForTest.Value ?? LauncherRoots.FromMachine(), logWarning)),
        },
    ];
}
