using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// Browser data is the one user data the cleanup deletes, so the gate is an exact list: profile folder plus a
/// spelled-out relative entry per browser family and data kind. These tests pin the list, and prove that
/// passwords, bookmarks, extensions and settings, traversal, other users' folders and wrong kinds are refused.
/// </summary>
public class BrowserDataSafetyTests
{
    private static readonly string Sandbox = Path.Combine(Path.GetTempPath(), "uu-browser-safety");
    private static readonly BrowserRoots Roots = new(Path.Combine(Sandbox, "Local"), Path.Combine(Sandbox, "Roaming"));
    private static readonly string ChromiumProfile = Path.Combine(Roots.LocalAppData, "Microsoft", "Edge", "User Data", "Default");
    private static readonly string FirefoxProfile = Path.Combine(Roots.AppData, "Mozilla", "Firefox", "Profiles", "abc.default");

    private static readonly string[] NeverFiles =
    [
        "Login Data", "Login Data For Account", "logins.json", "key4.db", "key3.db", "Bookmarks", "places.sqlite",
        "Favicons", "Local State", "Preferences", "Secure Preferences", "prefs.js", "Extensions", "Local Storage",
        "IndexedDB", "Web Data", "Web Data-journal",
    ];

    public static TheoryData<BrowserFamily, BrowserDataKind> AllKinds()
    {
        var data = new TheoryData<BrowserFamily, BrowserDataKind>();
        foreach (var family in Enum.GetValues<BrowserFamily>())
        {
            foreach (var kind in Enum.GetValues<BrowserDataKind>())
                data.Add(family, kind);
        }

        return data;
    }

    private static string ProfileOf(BrowserFamily family) => family == BrowserFamily.Chromium ? ChromiumProfile : FirefoxProfile;

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void Every_listed_entry_is_accepted_exactly(BrowserFamily family, BrowserDataKind kind)
    {
        var profile = ProfileOf(family);
        foreach (var entry in BrowserDataSafety.EntriesFor(family, kind))
        {
            var path = Path.Combine(profile, entry.Relative);
            Assert.True(BrowserDataSafety.IsAllowed(path, kind, profile, family, Roots), path);
            Assert.True(BrowserDataSafety.IsAllowed(path.ToUpperInvariant(), kind, profile.ToUpperInvariant(), family, Roots), path);
        }
    }

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void Every_never_file_is_refused_for_every_kind(BrowserFamily family, BrowserDataKind kind)
    {
        var profile = ProfileOf(family);
        foreach (var name in NeverFiles)
        {
            Assert.False(BrowserDataSafety.IsAllowed(Path.Combine(profile, name), kind, profile, family, Roots), name);
            Assert.False(BrowserDataSafety.IsAllowed(Path.Combine(profile, "Network", name), kind, profile, family, Roots), name);
            Assert.False(BrowserDataSafety.IsAllowed(Path.Combine(profile, name), kind, profile, null, Roots), name);
        }
    }

    [Fact]
    public void The_allow_lists_hold_no_protected_name()
    {
        foreach (var family in Enum.GetValues<BrowserFamily>())
        {
            foreach (var kind in Enum.GetValues<BrowserDataKind>())
            {
                foreach (var entry in BrowserDataSafety.EntriesFor(family, kind))
                {
                    foreach (var segment in entry.Relative.Split('\\'))
                        Assert.False(BrowserDataSafety.IsProtectedName(segment), $"{family} {kind} {entry.Relative}");
                }
            }
        }
    }

    [Fact]
    public void Every_firefox_sqlite_entry_comes_with_its_wal_and_shm_siblings()
    {
        var checkedAny = false;
        foreach (var kind in Enum.GetValues<BrowserDataKind>())
        {
            var names = BrowserDataSafety.EntriesFor(BrowserFamily.Firefox, kind).Select(e => e.Relative).ToList();
            foreach (var db in names.Where(n => n.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase)))
            {
                checkedAny = true;
                Assert.Contains(db + "-wal", names);
                Assert.Contains(db + "-shm", names);
                foreach (var sibling in new[] { db, db + "-wal", db + "-shm" })
                {
                    Assert.True(BrowserDataSafety.IsAllowed(
                        Path.Combine(FirefoxProfile, sibling), kind, FirefoxProfile, BrowserFamily.Firefox, Roots), sibling);
                }
            }
        }
        Assert.True(checkedAny);
    }

    [Fact]
    public void Chromium_offers_no_form_data_because_its_web_data_file_also_holds_cards_and_addresses()
    {
        Assert.False(BrowserDataSafety.IsOffered(BrowserFamily.Chromium, BrowserDataKind.FormData));
        Assert.True(BrowserDataSafety.IsOffered(BrowserFamily.Firefox, BrowserDataKind.FormData));
        Assert.True(BrowserDataSafety.IsProtectedName(Path.Combine(ChromiumProfile, "Web Data")));
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(ChromiumProfile, "Web Data"), BrowserDataKind.FormData, ChromiumProfile, BrowserFamily.Chromium, Roots));
    }

    [Fact]
    public void Firefox_offers_no_history_because_its_database_holds_the_bookmarks()
    {
        Assert.False(BrowserDataSafety.IsOffered(BrowserFamily.Firefox, BrowserDataKind.History));
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(FirefoxProfile, "places.sqlite"), BrowserDataKind.History, FirefoxProfile, BrowserFamily.Firefox, Roots));
    }

    [Fact]
    public void An_entry_of_another_kind_is_refused()
    {
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(ChromiumProfile, "History"), BrowserDataKind.Cookies, ChromiumProfile, BrowserFamily.Chromium, Roots));
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(ChromiumProfile, "Network", "Cookies"), BrowserDataKind.History, ChromiumProfile, BrowserFamily.Chromium, Roots));
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(ChromiumProfile, "cookies.sqlite"), BrowserDataKind.Cookies, ChromiumProfile, BrowserFamily.Chromium, Roots));
    }

    [Fact]
    public void A_path_with_dot_dot_that_leaves_the_entry_is_refused()
    {
        var cache = Path.Combine(ChromiumProfile, "GPUCache");
        Assert.True(BrowserDataSafety.IsAllowed(cache, BrowserDataKind.WebsiteCache, ChromiumProfile, null, Roots));
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(cache, "..", "Login Data"), BrowserDataKind.WebsiteCache, ChromiumProfile, null, Roots));
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(cache, "..", "Bookmarks"), BrowserDataKind.History, ChromiumProfile, null, Roots));

        // The entry spelled through a parent folder lands on the same file after normalising and is fine, but
        // a profile root that climbs out of the application data never is.
        var climbing = Path.Combine(Roots.LocalAppData, "..", "..", "Windows");
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(climbing, "History"), BrowserDataKind.History, climbing, null, Roots));
    }

    [Fact]
    public void A_profile_outside_the_own_application_data_is_refused()
    {
        var otherUser = Path.Combine(Path.GetPathRoot(Sandbox)!, "Users", "Someone", "AppData", "Local", "Google", "Chrome", "User Data", "Default");
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(otherUser, "History"), BrowserDataKind.History, otherUser, BrowserFamily.Chromium, Roots));

        var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32");
        Assert.False(BrowserDataSafety.IsAllowed(
            Path.Combine(system, "History"), BrowserDataKind.History, system, BrowserFamily.Chromium, Roots));
    }

    [Fact]
    public void The_application_data_folder_itself_is_not_a_profile()
    {
        Assert.False(BrowserDataSafety.IsAllowedProfileRoot(Roots.LocalAppData, Roots));
        Assert.False(BrowserDataSafety.IsAllowedProfileRoot(Roots.AppData, Roots));
        Assert.False(BrowserDataSafety.IsAllowedProfileRoot(Sandbox, Roots));
        Assert.True(BrowserDataSafety.IsAllowedProfileRoot(ChromiumProfile, Roots));
    }

    [Fact]
    public void Network_and_relative_paths_are_refused()
    {
        Assert.False(BrowserDataSafety.IsAllowed(@"\\server\share\Default\History", BrowserDataKind.History, @"\\server\share\Default", null, Roots));
        Assert.False(BrowserDataSafety.IsAllowed(@"Default\History", BrowserDataKind.History, @"Default", null, Roots));
        Assert.False(BrowserDataSafety.IsAllowed(null, BrowserDataKind.History, ChromiumProfile, null, Roots));
        Assert.False(BrowserDataSafety.IsAllowed(Path.Combine(ChromiumProfile, "History"), BrowserDataKind.History, "", null, Roots));
    }
}
