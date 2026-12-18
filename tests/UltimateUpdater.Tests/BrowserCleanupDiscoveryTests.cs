using System.Diagnostics;
using System.IO;
using UltimateUpdater.Services;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Install;

namespace UltimateUpdater.Tests;

/// <summary>
/// Browser discovery and cleaning over a fake application-data tree in a temporary folder: profiles are
/// found by folder name and the Firefox profile list, a profile path that leaves the browser's own folder is
/// refused, an open browser is never cleaned, and a clean removes exactly the allowed files and nothing else.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class BrowserCleanupDiscoveryTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(Path.GetTempPath(), "uu-browser-" + Guid.NewGuid().ToString("N"));
    private readonly BrowserRoots _roots;

    public BrowserCleanupDiscoveryTests()
    {
        _roots = new BrowserRoots(Path.Combine(_sandbox, "Local"), Path.Combine(_sandbox, "Roaming"));
        Directory.CreateDirectory(_roots.LocalAppData);
        Directory.CreateDirectory(_roots.AppData);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_sandbox, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string Write(string path, string content = "data")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string EdgeProfile(string name)
    {
        var profile = Path.Combine(_roots.LocalAppData, "Microsoft", "Edge", "User Data", name);
        Write(Path.Combine(profile, "Preferences"), "{}");
        return profile;
    }

    private CleanupService NewService(bool running = false) => new(new LoggingService())
    {
        BrowserRootsOverride = _roots,
        BrowserRunningProbe = _ => running,
    };

    private static CleanupTarget TargetFor(InstalledBrowser browser, BrowserDataKind kind) =>
        new($"browser:{browser.Id}:{kind}", "t", "d", CleanupKind.BrowserData, DefaultEnabled: false,
            CleanupRiskLevel.Considered, "c")
        {
            Browser = new BrowserDataSpec(browser, kind),
        };

    [Fact]
    public void Chromium_profiles_are_found_by_folder_name_and_a_preferences_file()
    {
        EdgeProfile("Default");
        EdgeProfile("Profile 1");
        EdgeProfile("System Profile");
        Directory.CreateDirectory(Path.Combine(_roots.LocalAppData, "Microsoft", "Edge", "User Data", "Profile 2"));

        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        Assert.Equal("edge", edge.Id);
        Assert.Equal(BrowserFamily.Chromium, edge.Family);
        Assert.Equal(["Default", "Profile 1"], edge.Profiles.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void A_browser_without_a_data_folder_is_not_installed()
    {
        Assert.Empty(BrowserCleanupDiscovery.Discover(_roots));

        Directory.CreateDirectory(Path.Combine(_roots.LocalAppData, "Google", "Chrome", "User Data"));
        Assert.Empty(BrowserCleanupDiscovery.Discover(_roots));
    }

    [Fact]
    public void Opera_keeps_its_profile_in_the_roaming_folder_and_its_cache_in_the_local_one()
    {
        var roaming = Path.Combine(_roots.AppData, "Opera Software", "Opera Stable");
        var local = Path.Combine(_roots.LocalAppData, "Opera Software", "Opera Stable");
        Write(Path.Combine(roaming, "Preferences"), "{}");
        Directory.CreateDirectory(local);

        var opera = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        Assert.Equal("opera", opera.Id);
        var profile = Assert.Single(opera.Profiles);
        Assert.Equal(roaming, profile.DataRoot);
        Assert.Equal(local, profile.CacheRoot);
    }

    private string FirefoxRoot => Path.Combine(_roots.AppData, "Mozilla", "Firefox");

    private void WriteProfilesIni(params string[] sections)
    {
        Directory.CreateDirectory(FirefoxRoot);
        File.WriteAllText(Path.Combine(FirefoxRoot, "profiles.ini"), string.Join("\r\n", sections));
    }

    [Fact]
    public void Firefox_profiles_are_resolved_from_profiles_ini_with_their_local_cache()
    {
        var profile = Path.Combine(FirefoxRoot, "Profiles", "abc.default-release");
        Directory.CreateDirectory(profile);
        var cache = Path.Combine(_roots.LocalAppData, "Mozilla", "Firefox", "Profiles", "abc.default-release");
        Directory.CreateDirectory(Path.Combine(cache, "cache2"));
        WriteProfilesIni(
            "[General]", "StartWithLastProfile=1", "",
            "[Profile0]", "Name=default-release", "IsRelative=1", "Path=Profiles/abc.default-release", "Default=1");

        var firefox = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        Assert.Equal(BrowserFamily.Firefox, firefox.Family);
        var found = Assert.Single(firefox.Profiles);
        Assert.Equal("default-release", found.Name);
        Assert.Equal(profile, found.DataRoot);
        Assert.Equal(cache, found.CacheRoot);
    }

    [Fact]
    public void An_absolute_firefox_profile_is_accepted_only_below_its_own_folder()
    {
        var inside = Path.Combine(FirefoxRoot, "Profiles", "inside");
        var outside = Path.Combine(_sandbox, "Elsewhere", "outside");
        Directory.CreateDirectory(inside);
        Directory.CreateDirectory(outside);
        WriteProfilesIni(
            "[Profile0]", "Name=in", "IsRelative=0", "Path=" + inside, "",
            "[Profile1]", "Name=out", "IsRelative=0", "Path=" + outside, "",
            "[Profile2]", "Name=climb", "IsRelative=1", @"Path=../../../Elsewhere/outside", "",
            "[Profile3]", "Name=share", "IsRelative=0", @"Path=\\server\share\profile");

        var firefox = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        Assert.Equal(["in"], firefox.Profiles.Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task A_running_browser_is_never_cleaned()
    {
        var profile = EdgeProfile("Default");
        var history = Write(Path.Combine(profile, "History"));
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        var outcome = await NewService(running: true).CleanAsync(
            TargetFor(edge, BrowserDataKind.History), null, CancellationToken.None);

        Assert.True(outcome.BrowserRunning);
        Assert.Equal(0, outcome.DeletedFiles);
        Assert.True(File.Exists(history));
    }

    [Fact]
    public async Task Cleaning_history_empties_the_history_database_and_removes_its_side_files()
    {
        var profile = EdgeProfile("Default");
        var kept = new[]
        {
            Path.Combine(profile, "Login Data"), Path.Combine(profile, "Bookmarks"), Path.Combine(profile, "Favicons"),
            Path.Combine(profile, "Web Data"), Path.Combine(profile, "Network", "Cookies"),
            Path.Combine(profile, "Preferences"), Path.Combine(_roots.LocalAppData, "Microsoft", "Edge", "User Data", "Local State"),
            Path.Combine(profile, "Extensions", "ext", "manifest.json"),
        };
        foreach (var file in kept)
            Write(file);

        var gone = new[] { "Visited Links", "Top Sites", "Top Sites-journal" }
            .Select(n => Write(Path.Combine(profile, n), new string('x', 100))).ToArray();
        var history = Path.Combine(profile, "History");
        FakeChromiumHistory.Create(history, urls: 400, downloads: 3);
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));
        var service = NewService();
        var target = TargetFor(edge, BrowserDataKind.History);

        var scan = await service.ScanAsync(target, CancellationToken.None);
        Assert.Equal(gone.Sum(TestSizes.Allocated), scan.Bytes - BrowserDatabaseCleaner.Measure(history, BrowserDatabaseOperation.ChromiumHistory));
        Assert.Equal(4, scan.Files);
        Assert.Equal("Default", Assert.Single(scan.Entries!).DisplayName);

        var outcome = await service.CleanAsync(target, null, CancellationToken.None);

        Assert.False(outcome.BrowserRunning);
        Assert.Equal(4, outcome.DeletedFiles);
        Assert.True(File.Exists(history), "the database is emptied, never deleted");
        Assert.Equal(0, FakeChromiumHistory.Count(history, "urls"));
        Assert.Equal(3, FakeChromiumHistory.Count(history, "downloads"));
        Assert.All(gone, f => Assert.False(File.Exists(f), f));
        Assert.All(kept, f => Assert.True(File.Exists(f), f));
    }

    [Fact]
    public async Task Cleaning_the_cache_empties_the_cache_folders_and_keeps_the_folders()
    {
        var profile = EdgeProfile("Default");
        Write(Path.Combine(profile, "Cache", "Cache_Data", "f_000001"));
        Write(Path.Combine(profile, "Cache", "Cache_Data", "sub", "f_000002"));
        Write(Path.Combine(profile, "DawnCache", "data_0"));
        var website = Write(Path.Combine(profile, "GPUCache", "data_0"));
        var untouched = Write(Path.Combine(profile, "Local Storage", "leveldb", "000003.log"));
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        var outcome = await NewService().CleanAsync(TargetFor(edge, BrowserDataKind.Cache), null, CancellationToken.None);

        Assert.Equal(3, outcome.DeletedFiles);
        Assert.True(Directory.Exists(Path.Combine(profile, "Cache", "Cache_Data")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(profile, "Cache", "Cache_Data")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(profile, "DawnCache")));
        Assert.True(File.Exists(website), "the website cache is its own row");
        Assert.True(File.Exists(untouched));
    }

    [Fact]
    public async Task Cleaning_the_website_cache_empties_only_its_folders()
    {
        var profile = EdgeProfile("Default");
        var kept = Write(Path.Combine(profile, "Cache", "Cache_Data", "f_000001"));
        Write(Path.Combine(profile, "Code Cache", "js", "index"));
        Write(Path.Combine(profile, "GPUCache", "data_0"));
        Write(Path.Combine(profile, "Service Worker", "CacheStorage", "abc", "0"));
        var script = Write(Path.Combine(profile, "Service Worker", "ScriptCache", "index"));
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        var outcome = await NewService().CleanAsync(TargetFor(edge, BrowserDataKind.WebsiteCache), null, CancellationToken.None);

        Assert.Equal(3, outcome.DeletedFiles);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(profile, "GPUCache")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(profile, "Code Cache")));
        Assert.True(File.Exists(kept));
        Assert.True(File.Exists(script), "only the cache storage of the service workers is on the list");
    }

    [Fact]
    public async Task The_browser_scan_lists_the_allocation_the_clean_then_frees()
    {
        var profile = EdgeProfile("Default");
        for (var i = 0; i < 10; i++)
            Write(Path.Combine(profile, "Cache", "Cache_Data", $"f_{i:D6}"), new string('x', 1_500 + i * 811));
        Write(Path.Combine(profile, "DawnCache", "data_0"), new string('y', 90_001));
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));
        var expected = TestSizes.AllocatedUnder(Path.Combine(profile, "Cache"))
            + TestSizes.AllocatedUnder(Path.Combine(profile, "DawnCache"));
        var service = NewService();
        var target = TargetFor(edge, BrowserDataKind.Cache);

        var scan = await service.ScanAsync(target, CancellationToken.None);
        var outcome = await service.CleanAsync(target, null, CancellationToken.None);

        Assert.Equal(expected, scan.Bytes);
        Assert.Equal(scan.Bytes, outcome.FreedBytes);
    }

    [Fact]
    public async Task A_browser_opened_during_the_run_stops_it_before_the_next_profile()
    {
        var first = EdgeProfile("Default");
        var second = EdgeProfile("Profile 1");
        var firstHistory = Write(Path.Combine(first, "Visited Links"));
        var secondHistory = Write(Path.Combine(second, "Visited Links"));
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));
        var service = NewService();
        // The browser "starts" as soon as the first profile has been cleaned.
        service.BrowserRunningProbe = _ => !File.Exists(firstHistory);

        var outcome = await service.CleanAsync(TargetFor(edge, BrowserDataKind.History), null, CancellationToken.None);

        Assert.False(File.Exists(firstHistory));
        Assert.True(File.Exists(secondHistory));
        Assert.False(outcome.BrowserRunning, "the first profile was cleaned, so the run is a partial success");
        Assert.Equal(1, outcome.DeletedFiles);
    }

    [Fact]
    public async Task A_browser_opened_during_a_pause_stops_the_profile_before_the_next_delete()
    {
        var profile = EdgeProfile("Default");
        var files = Enumerable.Range(0, 5)
            .Select(i => Write(Path.Combine(profile, "Cache", "Cache_Data", $"f_{i:D6}")))
            .ToList();
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));
        var gate = new PauseGate();
        var opened = false;
        var probes = 0;
        var service = NewService();
        // The run is paused right after the per-profile check; the browser is opened while it waits.
        service.BrowserRunningProbe = _ =>
        {
            if (++probes == 2)
                gate.Pause();

            return opened;
        };

        var run = Task.Run(() => service.CleanAsync(
            TargetFor(edge, BrowserDataKind.Cache), null, CancellationToken.None, pause: gate));
        await Task.Delay(500);
        Assert.False(run.IsCompleted, "the run should be waiting at the pause");
        opened = true;
        gate.Resume();

        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(outcome.BrowserRunning);
        Assert.Equal(0, outcome.DeletedFiles);
        Assert.All(files, f => Assert.True(File.Exists(f), f));
    }

    [Fact]
    public async Task A_browser_opened_during_a_pause_stops_the_run_before_the_next_file_entry()
    {
        var profile = EdgeProfile("Default");
        var files = new[] { "Visited Links", "Top Sites", "Top Sites-journal" }
            .Select(name => Write(Path.Combine(profile, name)))
            .ToList();
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));
        var gate = new PauseGate();
        var opened = false;
        var probes = 0;
        var service = NewService();
        // The run is paused right after the per-profile check; the browser is opened while it waits.
        service.BrowserRunningProbe = _ =>
        {
            if (++probes == 2)
                gate.Pause();

            return opened;
        };

        var run = Task.Run(() => service.CleanAsync(
            TargetFor(edge, BrowserDataKind.History), null, CancellationToken.None, pause: gate));
        await Task.Delay(500);
        Assert.False(run.IsCompleted, "the run should be waiting at the pause");
        opened = true;
        gate.Resume();

        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(outcome.BrowserRunning);
        Assert.Equal(0, outcome.DeletedFiles);
        Assert.All(files, f => Assert.True(File.Exists(f), f));
    }

    [Fact]
    public async Task A_pause_that_ends_with_the_browser_still_closed_goes_on_cleaning()
    {
        var profile = EdgeProfile("Default");
        var files = Enumerable.Range(0, 3)
            .Select(i => Write(Path.Combine(profile, "Cache", "Cache_Data", $"f_{i:D6}")))
            .ToList();
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));
        var gate = new PauseGate();
        var probes = 0;
        var service = NewService();
        service.BrowserRunningProbe = _=>
        {
            if (++probes == 2)
                gate.Pause();

            return false;
        };

        var run = Task.Run(() => service.CleanAsync(
            TargetFor(edge, BrowserDataKind.Cache), null, CancellationToken.None, pause: gate));
        await Task.Delay(300);
        gate.Resume();

        var outcome = await run.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(outcome.BrowserRunning);
        Assert.Equal(3, outcome.DeletedFiles);
        Assert.All(files, f => Assert.False(File.Exists(f), f));
    }

    [Fact]
    public async Task A_profile_the_user_deselected_is_left_alone()
    {
        var first = EdgeProfile("Default");
        var second = EdgeProfile("Profile 1");
        var firstHistory = Write(Path.Combine(first, "Visited Links"));
        var secondHistory = Write(Path.Combine(second, "Visited Links"));
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        await NewService().CleanAsync(TargetFor(edge, BrowserDataKind.History), null, CancellationToken.None,
            excludedEntryPaths: [second]);

        Assert.False(File.Exists(firstHistory));
        Assert.True(File.Exists(secondHistory));
    }

    [Fact]
    public async Task A_junction_inside_a_profile_is_never_followed()
    {
        var profile = EdgeProfile("Default");
        var outsideFolder = Path.Combine(_sandbox, "Outside");
        var victim = Write(Path.Combine(outsideFolder, "Cookies"));
        var junction = Path.Combine(profile, "Network");
        Assert.True(MakeJunction(junction, outsideFolder), "could not create the junction");
        var edge = Assert.Single(BrowserCleanupDiscovery.Discover(_roots));

        await NewService().CleanAsync(TargetFor(edge, BrowserDataKind.Cookies), null, CancellationToken.None);

        Assert.True(File.Exists(victim));
    }

    [Fact]
    public async Task A_profile_that_is_itself_a_junction_is_not_discovered_or_cleaned()
    {
        var real = Path.Combine(_sandbox, "RealProfile");
        var victim = Write(Path.Combine(real, "History"));
        Write(Path.Combine(real, "Preferences"), "{}");
        var userData = Path.Combine(_roots.LocalAppData, "Microsoft", "Edge", "User Data");
        Directory.CreateDirectory(userData);
        Assert.True(MakeJunction(Path.Combine(userData, "Default"), real), "could not create the junction");

        Assert.Empty(BrowserCleanupDiscovery.Discover(_roots));

        var forged = new InstalledBrowser(
            "edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"],
            [new BrowserProfile("Default", Path.Combine(userData, "Default"), Path.Combine(userData, "Default"))]);
        var outcome = await NewService().CleanAsync(TargetFor(forged, BrowserDataKind.History), null, CancellationToken.None);

        Assert.Equal(0, outcome.DeletedFiles);
        Assert.True(File.Exists(victim));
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
