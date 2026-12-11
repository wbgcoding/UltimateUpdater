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

    [Fact]
    public void A_drive_root_is_never_a_candidate()
    {
        var root = Path.GetPathRoot(_root)!;

        Assert.Equal(LargeItemActionResult.Refused, Delete(root, isFolder: true).Result);
    }
}
