using System.Diagnostics;
using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public class DirectorySizeWalkerTests : IDisposable
{
    private readonly string _root = Path.Combine(TestTempRun.Shared.Root, "wu-sizewalk-" + Guid.NewGuid());

    public DirectorySizeWalkerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var link in Directory.EnumerateDirectories(_root, "*", SearchOption.TopDirectoryOnly)
                     .Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0))
        {
            try { Directory.Delete(link); } catch { }
        }

        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static void WriteFile(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    /// <summary>What the file system reports for the named planted files (relative to the test folder).</summary>
    private long Allocated(params string[] files) =>
        files.Sum(f => TestSizes.Allocated(Path.Combine(_root, f.Replace('/', '\\'))));

    [Fact]
    public void A_junction_back_to_the_parent_returns_the_plain_total_and_terminates()
    {
        WriteFile(Path.Combine(_root, "a.bin"), 10);
        WriteFile(Path.Combine(_root, "sub", "b.bin"), 5);
        TestLinks.CreateJunction(Path.Combine(_root, "loop"), _root);
        TestLinks.CreateJunction(Path.Combine(_root, "sub", "loop2"), _root);

        var total = DirectorySizeWalker.Measure(_root, DirectorySizeWalker.DefaultMaxDepth, 20000);

        Assert.Equal(Allocated("a.bin", "sub/b.bin"), total);
    }

    [Fact]
    public void An_empty_directory_chain_deeper_than_the_bound_is_not_followed_further()
    {
        var path = _root;
        for (var i = 0; i < 6; i++)
            path = Path.Combine(path, "d" + i);
        WriteFile(Path.Combine(path, "deep.bin"), 7000);
        WriteFile(Path.Combine(_root, "d0", "shallow.bin"), 3000);

        Assert.Equal(Allocated("d0/shallow.bin"), DirectorySizeWalker.Measure(_root, maxDepth: 2, maxFiles: 100));
        Assert.Equal(
            TestSizes.AllocatedUnder(_root), DirectorySizeWalker.Measure(_root, maxDepth: 6, maxFiles: 100));
    }

    [Fact]
    public void Hidden_and_system_files_count_like_any_other_in_the_listing_based_total()
    {
        WriteFile(Path.Combine(_root, "plain.bin"), 10000);
        var hidden = Path.Combine(_root, "sub", "hidden.bin");
        WriteFile(hidden, 20000);
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var system = Path.Combine(_root, "sub", "system.bin");
        WriteFile(system, 40000);
        File.SetAttributes(system, FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);

        var expected = Allocated("plain.bin", "sub/hidden.bin", "sub/system.bin");
        Assert.True(expected > 0);
        Assert.Equal(expected, DirectorySizeWalker.Measure(_root, DirectorySizeWalker.DefaultMaxDepth, 20000));

        File.SetAttributes(system, FileAttributes.Normal);
    }

    [Fact]
    public void The_file_cap_ends_the_walk()
    {
        for (var i = 0; i < 10; i++)
            WriteFile(Path.Combine(_root, $"f{i}.bin"), 5000);

        // Every file is the same size, so a walk cut off after four counts four of them.
        Assert.Equal(4 * Allocated("f0.bin"), DirectorySizeWalker.Measure(_root, maxDepth: 3, maxFiles: 4));
    }

    [Fact]
    public void A_cancelled_token_stops_the_walk()
    {
        WriteFile(Path.Combine(_root, "a.bin"), 1);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => DirectorySizeWalker.Measure(_root, 3, 100, cts.Token));
    }

    [Fact]
    public void A_missing_root_measures_zero()
    {
        Assert.Equal(0, DirectorySizeWalker.Measure(Path.Combine(_root, "nope"), 3, 100));
    }

    [Fact]
    public void A_walk_inside_its_limits_is_exact_and_not_a_lower_bound()
    {
        WriteFile(Path.Combine(_root, "a.bin"), 10);
        WriteFile(Path.Combine(_root, "sub", "b.bin"), 5);

        var (bytes, lowerBound) = DirectorySizeWalker.MeasureWithLimit(_root, 8, 100);

        Assert.Equal(Allocated("a.bin", "sub/b.bin"), bytes);
        Assert.False(lowerBound);
    }

    [Fact]
    public void A_walk_that_hits_the_file_limit_is_a_lower_bound()
    {
        for (var i = 0; i < 5; i++)
            WriteFile(Path.Combine(_root, $"f{i}.bin"), 5000);

        var (bytes, lowerBound) = DirectorySizeWalker.MeasureWithLimit(_root, 8, 3);

        Assert.Equal(3 * Allocated("f0.bin"), bytes);
        Assert.True(lowerBound);
    }

    [Fact]
    public void A_walk_that_stops_at_the_depth_limit_with_folders_below_is_a_lower_bound()
    {
        WriteFile(Path.Combine(_root, "a.bin"), 10);
        WriteFile(Path.Combine(_root, "one", "b.bin"), 5);
        WriteFile(Path.Combine(_root, "one", "two", "c.bin"), 7);

        var (bytes, lowerBound) = DirectorySizeWalker.MeasureWithLimit(_root, 1, 100);

        Assert.Equal(Allocated("a.bin", "one/b.bin"), bytes);
        Assert.True(lowerBound);
    }
}
