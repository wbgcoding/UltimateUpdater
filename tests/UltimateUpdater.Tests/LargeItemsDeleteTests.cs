using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.LargeItems;

namespace UltimateUpdater.Tests;

/// <summary>
/// The permanent delete behind "What else is big?" on a real temp tree: it goes through handles opened and checked
/// first, so a path swapped for a junction after the list was built, or between the checks and the delete, is
/// refused and what the junction points at is never touched.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class LargeItemsDeleteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uu-large-del-" + Guid.NewGuid().ToString("N"));
    private readonly LoggingService _logging = new();

    public LargeItemsDeleteTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        CleanupSafety.BeforeLockOpenForTest.Value = null;
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool NotProtected(string path, bool isFolder) => false;

    private string Make(string relative, int bytes = 4096)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private LargeItemActionOutcome Delete(string path, bool isFolder, Func<string, bool, bool>? isProtected = null) =>
        LargeItemDeleter.Delete(path, isFolder, isProtected ?? NotProtected, _logging);

    [Fact]
    public void A_file_is_deleted_and_its_size_reported()
    {
        var file = Make(@"files\big.bin", 100_000);

        var outcome = Delete(file, isFolder: false);

        Assert.Equal(LargeItemActionResult.Done, outcome.Result);
        Assert.True(outcome.FreedBytes >= 100_000 || outcome.FreedBytes > 0);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void A_folder_is_deleted_with_everything_in_it_and_the_folder_itself_goes_last()
    {
        var kept = Make(@"keep\file.txt");
        var a = Make(@"tree\a.bin");
        var b = Make(@"tree\sub\deep\b.bin");
        Directory.CreateDirectory(Path.Combine(_root, @"tree\empty"));

        var outcome = Delete(Path.Combine(_root, "tree"), isFolder: true);

        Assert.Equal(LargeItemActionResult.Done, outcome.Result);
        Assert.False(Directory.Exists(Path.Combine(_root, "tree")));
        Assert.True(File.Exists(kept));
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
    }

    [Fact]
    public void A_missing_item_is_reported_as_gone_not_as_a_failure()
    {
        Assert.Equal(LargeItemActionResult.Vanished, Delete(Path.Combine(_root, "nope.bin"), isFolder: false).Result);
    }

    [Fact]
    public void A_protected_item_is_refused_with_the_real_protection_and_stays()
    {
        // The temp folder sits below the profile's AppData, which the real protection never lets go.
        var file = Make(@"files\appdata.bin");

        Assert.Equal(LargeItemActionResult.Refused, LargeItemDeleter.Delete(file, false, _logging).Result);
        Assert.Equal(LargeItemActionResult.Refused, LargeItemDeleter.Delete(Path.GetDirectoryName(file)!, true, _logging).Result);
        Assert.Equal(LargeItemActionResult.Refused, LargeItemDeleter.Recycle(file, false, _logging).Result);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void A_folder_swapped_for_a_junction_after_the_list_was_built_is_refused()
    {
        var outside = Make(@"outside\precious.bin");
        var victim = Path.Combine(_root, "victim");
        Directory.CreateDirectory(victim);
        File.WriteAllBytes(Path.Combine(victim, "x.bin"), new byte[10]);

        // The list said "folder"; by the time the delete runs the same path is a junction to another folder.
        Directory.Delete(victim, recursive: true);
        TestLinks.CreateJunction(victim, Path.GetDirectoryName(outside)!);

        var outcome = Delete(victim, isFolder: true);

        Assert.Equal(LargeItemActionResult.Refused, outcome.Result);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void A_swap_that_happens_during_the_re_check_is_caught_too()
    {
        var outside = Make(@"outside\precious.bin");
        var victim = Path.Combine(_root, "victim");
        Directory.CreateDirectory(victim);
        File.WriteAllBytes(Path.Combine(victim, "x.bin"), new byte[10]);

        // The swap runs inside the protection check, the first thing the delete does.
        var swapped = false;
        bool Swapper(string path, bool isFolder)
        {
            if (!swapped)
            {
                swapped = true;
                Directory.Delete(victim, recursive: true);
                TestLinks.CreateJunction(victim, Path.GetDirectoryName(outside)!);
            }

            return false;
        }

        Assert.Equal(LargeItemActionResult.Refused, Delete(victim, isFolder: true, Swapper).Result);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void A_swap_between_the_checks_and_the_lock_is_refused_by_the_lock()
    {
        var outside = Make(@"outside\precious.bin");
        var victim = Path.Combine(_root, "victim");
        Directory.CreateDirectory(victim);
        File.WriteAllBytes(Path.Combine(victim, "x.bin"), new byte[10]);

        // The window between the ancestry check and the open of the root: the last place a swap can happen.
        CleanupSafety.BeforeLockOpenForTest.Value = path =>
        {
            if (string.Equals(path, victim, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(victim, recursive: true);
                TestLinks.CreateJunction(victim, Path.GetDirectoryName(outside)!);
            }
        };

        var outcome = Delete(victim, isFolder: true);

        Assert.Equal(LargeItemActionResult.Refused, outcome.Result);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void A_file_reached_through_a_junction_is_refused()
    {
        var outside = Make(@"outside\precious.bin");
        var link = Path.Combine(_root, "link");
        TestLinks.CreateJunction(link, Path.GetDirectoryName(outside)!);

        var outcome = Delete(Path.Combine(link, "precious.bin"), isFolder: false);

        Assert.Equal(LargeItemActionResult.Refused, outcome.Result);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void A_junction_inside_a_deleted_folder_is_left_alone_and_keeps_the_folder()
    {
        var outside = Make(@"outside\precious.bin");
        var own = Make(@"tree\own.bin");
        var link = Path.Combine(_root, "tree", "link");
        TestLinks.CreateJunction(link, Path.GetDirectoryName(outside)!);

        var outcome = Delete(Path.Combine(_root, "tree"), isFolder: true);

        Assert.Equal(LargeItemActionResult.Failed, outcome.Result);
        Assert.True(File.Exists(outside));
        Assert.False(File.Exists(own));
        Assert.True(Directory.Exists(link));
    }

    private LargeItemActionOutcome Recycle(
        string path, bool isFolder, Func<string, LoggingService, CancellationToken, bool> shell) =>
        LargeItemDeleter.Recycle(path, isFolder, NotProtected, _logging, CancellationToken.None, shell);

    [Fact]
    public void A_folder_swapped_for_a_junction_just_before_the_recycle_is_refused_and_the_shell_never_called()
    {
        var outside = Make(@"outside\precious.bin");
        var victim = Path.Combine(_root, "victim");
        Directory.CreateDirectory(victim);
        File.WriteAllBytes(Path.Combine(victim, "x.bin"), new byte[10]);

        // The window after the checks and the parent lock, before the pin is opened: the parent is what gets locked.
        CleanupSafety.BeforeLockOpenForTest.Value = path =>
        {
            if (string.Equals(path, _root, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(victim, recursive: true);
                TestLinks.CreateJunction(victim, Path.GetDirectoryName(outside)!);
            }
        };

        var called = false;
        var outcome = Recycle(victim, isFolder: true, (_, _, _) => called = true);

        Assert.Equal(LargeItemActionResult.Refused, outcome.Result);
        Assert.False(called);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void A_leaf_swapped_for_a_junction_during_the_shell_call_is_never_reported_as_recycled()
    {
        var outside = Make(@"outside\precious.bin");
        var victim = Path.Combine(_root, "victim");
        Directory.CreateDirectory(victim);
        File.WriteAllBytes(Path.Combine(victim, "x.bin"), new byte[10]);
        var moved = victim + ".moved";

        // The shell resolves the path again: here it finds a junction and removes just that link.
        var outcome = Recycle(victim, isFolder: true, (path, _, _) =>
        {
            Directory.Move(path, moved);
            TestLinks.CreateJunction(path, Path.GetDirectoryName(outside)!);
            Directory.Delete(path); // a junction goes as a link, its target is not touched
            return true;
        });

        Assert.Equal(LargeItemActionResult.Failed, outcome.Result);
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(Path.Combine(moved, "x.bin")));
    }

    [Fact]
    public void A_file_the_shell_could_not_recycle_is_a_failure_and_stays()
    {
        var file = Make(@"files\kept.bin");

        var outcome = Recycle(file, isFolder: false, (_, _, _) => false);

        Assert.Equal(LargeItemActionResult.Failed, outcome.Result);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void A_missing_item_is_not_recycled_and_reported_as_gone()
    {
        var outcome = Recycle(Path.Combine(_root, "nope.bin"), isFolder: false, (_, _, _) => true);

        Assert.Equal(LargeItemActionResult.Vanished, outcome.Result);
    }

    [Fact]
    public void A_real_recycle_moves_the_pinned_file_into_the_bin_and_is_reported_done()
    {
        var file = Make("wu-recyclebin-large-" + Guid.NewGuid().ToString("N") + ".bin", 2048);
        try
        {
            var outcome = LargeItemDeleter.Recycle(file, false, NotProtected, _logging, CancellationToken.None);

            Assert.Equal(LargeItemActionResult.Done, outcome.Result);
            Assert.False(File.Exists(file));
        }
        finally
        {
            File.Delete(file);
            RecycledItemCleanup.Remove(file);
        }
    }

    [Theory]
    [InlineData(@"\\?\C:\$RECYCLE.BIN\S-1-5-21-1-2-3-1001\$RABC123", true)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21-1-2-3-1001\$RABC123.txt", true)]
    [InlineData(@"\\?\D:\$RECYCLE.BIN\S-1-5-21-1-2-3-1001", true)]
    [InlineData(@"\\?\C:\Users\x\wu-recyclebin-a.bin", false)]
    [InlineData(@"\\?\C:\data\$RECYCLE.BIN", false)]
    [InlineData(@"\\?\C:\Temp\$Recycle.Bin\S-1\x", false)]
    [InlineData(@"\\?\C:\$RECYCLE.BIN", false)]
    public void Only_a_path_below_a_volumes_recycle_bin_counts_as_recycled(string finalPath, bool expected) =>
        Assert.Equal(expected, LargeItemPin.IsInRecycleBin(finalPath));

    [Fact]
    public void A_subfolder_swapped_for_a_junction_after_the_files_went_keeps_the_folder_and_what_it_points_at()
    {
        var outside = Make(@"outside\precious.bin");
        Make(@"tree\a.bin");
        var sub = Path.Combine(_root, "tree", "sub");
        Directory.CreateDirectory(sub);

        LargeItemDeleter.BeforeEmptyFoldersForTest.Value = _ =>
        {
            Directory.Delete(sub);
            TestLinks.CreateJunction(sub, Path.GetDirectoryName(outside)!);
        };

        try
        {
            var outcome = Delete(Path.Combine(_root, "tree"), isFolder: true);

            Assert.Equal(LargeItemActionResult.Failed, outcome.Result);
            Assert.True(File.Exists(outside));
            Assert.True(Directory.Exists(Path.Combine(_root, "tree")));
        }
        finally
        {
            LargeItemDeleter.BeforeEmptyFoldersForTest.Value = null;
        }
    }

    [Fact]
    public void A_drive_root_is_never_a_candidate()
    {
        var root = Path.GetPathRoot(_root)!;

        Assert.Equal(LargeItemActionResult.Refused, Delete(root, isFolder: true).Result);
    }
}
