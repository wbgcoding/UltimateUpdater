using System.Diagnostics;
using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// Launcher cache discovery over a fake Steam folder, library list and profile folders in a temporary folder:
/// only cache folders are offered, never an installed game, a running download or workshop content, and a
/// library path that is a link or a network share is refused.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class LauncherCacheDiscoveryTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(Path.GetTempPath(), "uu-launcher-" + Guid.NewGuid().ToString("N"));
    private readonly string _steam;
    private readonly string _local;
    private readonly string _roaming;

    public LauncherCacheDiscoveryTests()
    {
        _steam = Path.Combine(_sandbox, "Steam");
        _local = Path.Combine(_sandbox, "Local");
        _roaming = Path.Combine(_sandbox, "Roaming");
        foreach (var folder in new[] { _steam, _local, _roaming })
            Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        try
        {
            // A junction made by a test goes first, so removing the tree never follows it.
            foreach (var directory in Directory.EnumerateDirectories(_sandbox, "*", SearchOption.AllDirectories)
                         .Where(d => new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)).ToList())
            {
                Directory.Delete(directory);
            }

            Directory.Delete(_sandbox, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort: the sandbox is a throw-away folder
        }
    }

    private string Make(params string[] parts)
    {
        var path = Path.Combine(parts);
        Directory.CreateDirectory(path);
        return path;
    }

    private void WriteLibraryList(params string[] libraryPaths)
    {
        var lines = new List<string> { "\"libraryfolders\"", "{" };
        for (var index = 0; index < libraryPaths.Length; index++)
        {
            lines.Add($"\t\"{index}\"");
            lines.Add("\t{");
            lines.Add($"\t\t\"path\"\t\t\"{libraryPaths[index].Replace(@"\", @"\\")}\"");
            lines.Add("\t\t\"label\"\t\t\"\"");
            lines.Add($"\t\t\"contentid\"\t\t\"123\"");
            lines.Add("\t\t\"apps\"");
            lines.Add("\t\t{");
            lines.Add("\t\t\t\"440\"\t\t\"1234\"");
            lines.Add("\t\t}");
            lines.Add("\t}");
        }

        lines.Add("}");
        Directory.CreateDirectory(Path.Combine(_steam, "steamapps"));
        File.WriteAllLines(Path.Combine(_steam, "steamapps", "libraryfolders.vdf"), lines);
    }

    private IReadOnlyList<string> Discover(List<string>? log = null) =>
        LauncherCacheDiscovery.Discover(new LauncherRoots(_steam, _local, _roaming), log is null ? null : log.Add);

    [Fact]
    public void Only_the_cache_folders_of_steam_are_offered_never_games_downloads_or_workshop()
    {
        var http = Make(_steam, "appcache", "httpcache");
        var html = Make(_steam, "htmlcache");
        var shader = Make(_steam, "steamapps", "shadercache");
        Make(_steam, "appcache", "stats");
        var common = Make(_steam, "steamapps", "common", "SomeGame");
        Make(common, "cache");
        Make(_steam, "steamapps", "downloading", "440");
        Make(_steam, "steamapps", "workshop", "content");
        Make(_steam, "userdata", "1234", "remote");
        var second = Make(_sandbox, "Library2");
        var secondShader = Make(second, "steamapps", "shadercache");
        Make(second, "steamapps", "common", "OtherGame");
        WriteLibraryList(_steam, second);

        var offered = Discover();

        Assert.Equal(
            new[] { http, html, shader, secondShader }.Order(StringComparer.OrdinalIgnoreCase),
            offered.Order(StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(offered, p => p.Contains("common", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(offered, p => p.Contains("downloading", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(offered, p => p.Contains("workshop", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(offered, p => p.Contains("userdata", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_cache_folder_that_is_not_there_is_not_offered()
    {
        Make(_steam, "steamapps", "common", "SomeGame");

        Assert.Empty(Discover());
    }

    [Fact]
    public void A_library_path_through_a_junction_is_refused()
    {
        var real = Make(_sandbox, "RealLibrary");
        Make(real, "steamapps", "shadercache");
        var link = Path.Combine(_sandbox, "LinkedLibrary");
        Assert.True(MakeJunction(link, real), "could not create the junction");
        WriteLibraryList(_steam, link);
        var log = new List<string>();

        var offered = Discover(log);

        Assert.Empty(offered);
        Assert.DoesNotContain(offered, p => p.StartsWith(link, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(log, line => line.Contains("LinkedLibrary", StringComparison.Ordinal));
    }

    [Fact]
    public void A_cache_folder_that_is_itself_a_junction_is_refused()
    {
        var outside = Make(_sandbox, "Elsewhere", "Precious");
        Make(_steam, "appcache");
        Assert.True(MakeJunction(Path.Combine(_steam, "appcache", "httpcache"), outside), "could not create the junction");

        Assert.Empty(Discover());
    }

    [Fact]
    public void A_library_path_on_a_network_share_is_refused()
    {
        WriteLibraryList(_steam, @"\\server\share\SteamLibrary", "//server/share/other");
        var log = new List<string>();

        Assert.Empty(Discover(log));
        Assert.Contains(log, line => line.Contains("server", StringComparison.Ordinal));
    }

    [Fact]
    public void A_steam_folder_that_is_a_network_share_gives_nothing()
    {
        Make(_steam, "appcache", "httpcache");

        var offered = LauncherCacheDiscovery.Discover(new LauncherRoots(@"\\server\share\Steam", _local, _roaming));

        Assert.Empty(offered);
    }

    [Fact]
    public void Only_the_name_path_values_of_the_library_list_are_read()
    {
        var decoy = Make(_sandbox, "Decoy");
        Make(decoy, "steamapps", "shadercache");
        Directory.CreateDirectory(Path.Combine(_steam, "steamapps"));
        File.WriteAllText(Path.Combine(_steam, "steamapps", "libraryfolders.vdf"),
            $"\"libraryfolders\"\n{{\n\t\"label\"\t\"{decoy.Replace(@"\", @"\\")}\"\n\t\"mountpath\"\t\"{decoy.Replace(@"\", @"\\")}\"\n}}\n");

        Assert.Empty(Discover());
    }

    [Fact]
    public void Epic_battlenet_and_ea_offer_only_their_cache_folders()
    {
        var epicSaved = Path.Combine(_local, "EpicGamesLauncher", "Saved");
        var web = Make(epicSaved, "webcache");
        var web4430 = Make(epicSaved, "webcache_4430");
        Make(epicSaved, "Config");
        Make(epicSaved, "SaveGames");
        Make(epicSaved, "Logs");
        var battleLocal = Make(_local, "Battle.net", "Cache");
        Make(_local, "Battle.net", "Account");
        var battleRoaming = Make(_roaming, "Battle.net", "Cache");
        var ea = Make(_local, "Electronic Arts", "EA Desktop", "cache");
        Make(_local, "Electronic Arts", "EA Desktop", "Settings");

        CleanupSafety.LocalAppDataForTest.Value = _local;
        IReadOnlyList<string> offered;
        try
        {
            offered = Discover();
        }
        finally
        {
            CleanupSafety.LocalAppDataForTest.Value = null;
        }

        Assert.Equal(
            new[] { web, web4430, battleLocal, battleRoaming, ea }.Order(StringComparer.OrdinalIgnoreCase),
            offered.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_catalogue_row_is_a_safe_default_on_cache_row_over_exactly_those_folders()
    {
        var http = Make(_steam, "appcache", "httpcache");
        CleanupCatalog.LauncherRootsForTest.Value = new LauncherRoots(_steam, _local, _roaming);
        try
        {
            var row = Assert.Single(CleanupCatalog.Build(), t => t.Id == "launcher-caches");

            Assert.Equal(CleanupKind.Directories, row.Kind);
            Assert.True(row.DefaultEnabled);
            Assert.Equal(CleanupRiskLevel.Safe, row.RiskLevel);
            Assert.False(row.NeedsElevation);
            Assert.Equal(CleanupCatalog.CacheMinFileAge, row.MinFileAge);
            Assert.Equal([http], row.Directories);
            Assert.Equal(CleanupGroupKey.Caches, CleanupGroups.For(row));
        }
        finally
        {
            CleanupCatalog.LauncherRootsForTest.Value = null;
        }
    }

    [Fact]
    public void The_epic_web_cache_name_is_allowed_only_directly_under_its_own_folder()
    {
        var local = Path.Combine(_sandbox, "L");
        var saved = Path.Combine(local, "EpicGamesLauncher", "Saved");

        Assert.True(CleanupSafety.IsEpicWebCache(Path.Combine(saved, "webcache"), local));
        Assert.True(CleanupSafety.IsEpicWebCache(Path.Combine(saved, "webcache_4430"), local));
        Assert.True(CleanupSafety.IsEpicWebCache(Path.Combine(saved, "WebCache_4147", "Cache"), local));

        Assert.False(CleanupSafety.IsEpicWebCache(Path.Combine(saved, "webcache_x"), local));
        Assert.False(CleanupSafety.IsEpicWebCache(Path.Combine(saved, "webcachefoo"), local));
        Assert.False(CleanupSafety.IsEpicWebCache(Path.Combine(saved, "Config"), local));
        Assert.False(CleanupSafety.IsEpicWebCache(saved, local));
        Assert.False(CleanupSafety.IsEpicWebCache(Path.Combine(local, "EpicGamesLauncher", "webcache"), local));
        Assert.False(CleanupSafety.IsEpicWebCache(Path.Combine(local, "Microsoft", "Windows", "WebCache"), local));
        Assert.False(CleanupSafety.IsEpicWebCache(Path.Combine(_sandbox, "Other", "EpicGamesLauncher", "Saved", "webcache"), local));
        Assert.False(CleanupSafety.IsEpicWebCache(Path.Combine(saved, "webcache"), string.Empty));
    }

    [Fact]
    public void The_windows_web_cache_stays_refused_by_the_safety_gate()
    {
        var windowsWebCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "WebCache");

        Assert.False(CleanupSafety.IsSafeToEmpty(windowsWebCache, out var reason));
        Assert.Contains("not a temp or cache", reason, StringComparison.Ordinal);
    }

    private static bool MakeJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            ArgumentList = { "/c", "mklink", "/J", link, target },
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 && Directory.Exists(link);
    }
}
