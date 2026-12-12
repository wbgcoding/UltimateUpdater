using System.Security.AccessControl;
using System.Security.Principal;
using UltimateUpdater.Services.Cleanup.LargeItems;

namespace UltimateUpdater.Tests;

/// <summary>The drive scan behind "What else is big?": read only, links never followed, chains collapsed.</summary>
[Trait("Layer", "Integration")]
public sealed class LargeItemScannerTests : IDisposable
{
    private const int MiB = 1024 * 1024;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uu-large-" + Guid.NewGuid().ToString("N"));

    private readonly List<string> _locked = [];

    public LargeItemScannerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var dir in _locked)
            Unlock(dir);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Refuses listing <paramref name="dir"/> for the current user. Every lock is undone in
    /// <see cref="Dispose"/>; a run killed before that is cleaned by the owner resetting the ACL (the owner may always
    /// change it), which is what the bgtest prune of the test queue does.</summary>
    private void Lock(string dir)
    {
        var info = new DirectoryInfo(dir);
        var security = info.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
        info.SetAccessControl(security);
        _locked.Add(dir);
    }

    /// <summary>Removes the deny rules that name the current user (an inheritance reset would keep them).</summary>
    private static void Unlock(string dir)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            var security = info.GetAccessControl();
            var me = WindowsIdentity.GetCurrent().User!;
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Deny && rule.IdentityReference.Equals(me))
                    security.RemoveAccessRuleSpecific(rule);
            }
            info.SetAccessControl(security);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }
    }

    private string Plant(string relative, int bytes)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static Task<LargeItemReport> ScanAsync(string root, CancellationToken ct = default, int top = 100) =>
        LargeItemScanner.ScanAsync(root, top, null, static (_, _) => false, ct);

    [Fact]
    public async Task The_largest_files_and_folders_come_back_biggest_first()
    {
        var a = Plant("a.bin", 3 * MiB);
        var b = Plant(@"sub\b.bin", 2 * MiB);
        var c = Plant(@"sub\c.bin", 1 * MiB);
        var d = Plant(@"other\d.bin", MiB / 2);
        Plant(@"other\e.bin", MiB / 2 - 4096);

        var report = await ScanAsync(_root);

        Assert.Equal([a, b, c, d], report.Files.Take(4).Select(item => item.Path));
        Assert.Equal(TestSizes.Allocated(a), report.Files[0].Bytes);
        Assert.Equal(0, report.Unreadable);
        var sub = Path.Combine(_root, "sub");
        Assert.Equal(TestSizes.AllocatedUnder(sub), report.Folders.Single(item => item.Path == sub).Bytes);
        Assert.Equal(report.Folders.OrderByDescending(item => item.Bytes).Select(item => item.Path),
            report.Folders.Select(item => item.Path));
        Assert.All(report.Files, item => Assert.True(item.LastWrite > DateTime.Now.AddHours(-1)));
    }

    [Fact]
    public async Task Only_the_top_count_is_kept()
    {
        for (var i = 1; i <= 6; i++)
            Plant($"f{i}.bin", i * 64 * 1024);

        var report = await ScanAsync(_root, top: 3);

        Assert.Equal(3, report.Files.Count);
        Assert.Equal(["f6.bin", "f5.bin", "f4.bin"], report.Files.Select(item => Path.GetFileName(item.Path)));
    }

    [Fact]
    public async Task A_junction_is_never_followed()
    {
        var outside = Path.Combine(Path.GetTempPath(), "uu-large-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllBytes(Path.Combine(outside, "huge.bin"), new byte[8 * MiB]);
            Plant("small.bin", 64 * 1024);
            TestLinks.CreateJunction(Path.Combine(_root, "link"), outside);

            var report = await ScanAsync(_root);

            Assert.DoesNotContain(report.Files, item => item.Path.Contains("huge.bin"));
            Assert.DoesNotContain(report.Folders, item => item.Path.Contains("link"));
            Assert.Single(report.Files);
            Assert.True(File.Exists(Path.Combine(outside, "huge.bin")));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task A_chain_of_folders_holding_nearly_everything_collapses_into_the_deepest_one()
    {
        var big = Plant(@"x\y\z\big.bin", 4 * MiB);
        Plant(@"x\y\z\second.bin", 3 * MiB);
        Plant(@"x\small.bin", 100 * 1024);

        var report = await ScanAsync(_root);

        // x holds 98 % in y, y holds 100 % in z; z splits its size over two files, so z is the one that stays.
        Assert.Equal([Path.Combine(_root, @"x\y\z")], report.Folders.Select(item => item.Path));
        Assert.Equal(big, report.Files[0].Path);
    }

    [Fact]
    public async Task A_folder_below_the_dominant_share_stays_listed_next_to_its_parent()
    {
        Plant(@"p\q\one.bin", 2 * MiB);
        Plant(@"p\two.bin", 2 * MiB);

        var report = await ScanAsync(_root);

        Assert.Contains(report.Folders, item => item.Path == Path.Combine(_root, "p"));
    }

    [Fact]
    public async Task A_folder_that_cannot_be_read_is_counted_and_skipped()
    {
        Plant("open.bin", 64 * 1024);
        var locked = Path.Combine(_root, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllBytes(Path.Combine(locked, "hidden.bin"), new byte[MiB]);
        Lock(locked);

        var report = await ScanAsync(_root);

        Assert.Equal(1, report.Unreadable);
        Assert.DoesNotContain(report.Files, item => item.Path.Contains("hidden.bin"));
    }

    [Fact]
    public void Disposing_the_fixture_frees_a_locked_folder_and_deletes_the_whole_root()
    {
        var fixture = new LargeItemScannerTests();
        var locked = Path.Combine(fixture._root, "a", "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllBytes(Path.Combine(locked, "hidden.bin"), new byte[16]);
        try
        {
            fixture.Lock(locked);
            Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(locked));
        }
        finally
        {
            fixture.Dispose();
        }

        Assert.False(Directory.Exists(fixture._root));
    }

    [Fact]
    public async Task The_protection_rule_decides_which_items_can_be_deleted_later()
    {
        var kept = Plant("kept.bin", MiB);
        Plant("system.bin", 2 * MiB);

        var report = await LargeItemScanner.ScanAsync(
            _root, 10, null, static (path, _) => path.EndsWith("system.bin", StringComparison.Ordinal), CancellationToken.None);

        Assert.True(report.Files.Single(item => item.Path.EndsWith("system.bin")).IsProtected);
        Assert.False(report.Files.Single(item => item.Path == kept).IsProtected);
    }

    [Fact]
    public async Task A_cancelled_scan_stops_quickly()
    {
        for (var i = 0; i < 400; i++)
            Plant($@"d{i}\f.bin", 4096);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ScanAsync(_root, cts.Token));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_missing_or_relative_root_gives_an_empty_report()
    {
        var missing = await ScanAsync(Path.Combine(_root, "nope"));
        var relative = await ScanAsync("relative");

        Assert.Empty(missing.Files);
        Assert.Empty(relative.Folders);
    }

    [Fact]
    public void Windows_and_the_profile_settings_are_protected_whatever_the_validator_says()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.True(LargeItemProtection.IsProtected(windows, isFolder: true));
        Assert.True(LargeItemProtection.IsProtected(Path.Combine(windows, "notepad.exe"), isFolder: false));
        Assert.True(LargeItemProtection.IsProtected(Path.Combine(local, "Anything", "big.bin"), isFolder: false));
        Assert.True(LargeItemProtection.IsProtected(Path.GetPathRoot(windows)!, isFolder: true));
        Assert.True(LargeItemProtection.IsProtected(@"\\server\share\x.bin", isFolder: false));
        Assert.True(LargeItemProtection.IsProtected("relative.bin", isFolder: false));
        Assert.True(LargeItemProtection.IsProtected(Path.Combine(windows, "..", "Windows", "x.bin"), isFolder: false));
    }
}
