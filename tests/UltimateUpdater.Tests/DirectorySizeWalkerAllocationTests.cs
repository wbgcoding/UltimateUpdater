using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The folder size the cleanup lists is the space the files take up on the drive, the unit a clean frees
/// (<c>FILE_STANDARD_INFO.AllocationSize</c>), not the length of their content. Real files on the host disk.
/// </summary>
[Trait("Layer", "Integration")]
public class DirectorySizeWalkerAllocationTests : IDisposable
{
    private const int Deep = DirectorySizeWalker.DefaultMaxDepth;

    private readonly string _root = Path.Combine(TestTempRun.Shared.Root, "wu-alloc-" + Guid.NewGuid());

    public DirectorySizeWalkerAllocationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static void WriteFile(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    [Fact]
    public void A_thousand_one_byte_files_count_what_the_file_system_reports_for_them()
    {
        var files = Enumerable.Range(0, 1000).Select(i => Path.Combine(_root, $"f{i}.bin")).ToList();
        foreach (var file in files)
            WriteFile(file, [1]);

        var expected = files.Sum(TestSizes.Allocated);
        var measured = DirectorySizeWalker.MeasureDetailed(_root, Deep, 20000);

        Assert.Equal(expected, measured.Allocated);
        Assert.Equal(1000, measured.Logical);
        Assert.False(measured.IsLowerBound);
    }

    [Fact]
    public void The_measured_size_is_what_a_clean_frees_for_the_same_files()
    {
        var rootFinalPath = RootFinalPathOf(_root);
        var files = Enumerable.Range(0, 40).Select(n => Path.Combine(_root, $"f{n}.bin")).ToList();
        for (var n = 0; n < files.Count; n++)
            WriteFile(files[n], new byte[(n * 997) % 9000 + 1]);
        var big = Path.Combine(_root, "sub", "big.bin");
        WriteFile(big, new byte[300_000]);
        files.Add(big);

        var measured = DirectorySizeWalker.Measure(_root, Deep, 20000);

        long freed = 0;
        foreach (var file in files)
        {
            var outcome = VerifiedDelete.TryDeleteFile(rootFinalPath, file, out var size);
            Assert.Equal(VerifiedDelete.Outcome.Deleted, outcome);
            freed += size;
        }

        Assert.Equal(freed, measured);
    }

    /// <summary>The folder's final path as the delete gate wants it, taken from a throwaway file inside it.</summary>
    private static string RootFinalPathOf(string root)
    {
        var anchor = Path.Combine(root, "anchor.tmp");
        File.WriteAllText(anchor, "x");
        string result;
        using (var handle = File.OpenHandle(anchor))
            result = Path.GetDirectoryName(VerifiedDelete.FinalPathOf(handle))!;

        File.Delete(anchor);
        return result;
    }

    [Fact]
    public void A_one_megabyte_file_counts_its_allocation()
    {
        var file = Path.Combine(_root, "big.bin");
        WriteFile(file, new byte[1024 * 1024]);

        var measured = DirectorySizeWalker.MeasureDetailed(_root, Deep, 100);

        Assert.Equal(TestSizes.Allocated(file), measured.Allocated);
        Assert.InRange(measured.Allocated, 1024 * 1024, 2 * 1024 * 1024);
        Assert.Equal(1024 * 1024, measured.Logical);
    }

    [Fact]
    public void A_file_with_a_second_name_counts_nothing()
    {
        var original = Path.Combine(_root, "keep", "data.bin");
        WriteFile(original, new byte[256 * 1024]);
        var alias = Path.Combine(_root, "alias", "data.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(alias)!);
        TestLinks.CreateHardLink(alias, original);
        Assert.Equal(2u, TestSizes.Links(original));

        Assert.Equal(0, DirectorySizeWalker.Measure(_root, Deep, 100));

        File.Delete(alias);
        Assert.Equal(TestSizes.Allocated(original), DirectorySizeWalker.Measure(_root, Deep, 100));
    }

    [Fact]
    public void A_compressed_file_counts_its_compressed_size()
    {
        var file = Path.Combine(_root, "packed.bin");
        WriteFile(file, Enumerable.Repeat((byte)'a', 1024 * 1024).ToArray());
        using (var handle = File.OpenHandle(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            ushort format = 1;
            if (!DeviceIoControl(handle, 0x9C040, ref format, sizeof(ushort), IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        var measured = DirectorySizeWalker.MeasureDetailed(_root, Deep, 100);

        Assert.Equal(TestSizes.Allocated(file), measured.Allocated);
        Assert.InRange(measured.Allocated, 0, 1024 * 1024 - 1);
        Assert.Equal(1024 * 1024, measured.Logical);
    }

    [Fact]
    public void A_folder_that_is_a_link_is_not_followed_and_hidden_files_count()
    {
        var real = Path.Combine(_root, "real");
        WriteFile(Path.Combine(real, "a.bin"), new byte[100_000]);
        var hidden = Path.Combine(real, "h.bin");
        WriteFile(hidden, new byte[100_000]);
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        TestLinks.CreateJunction(Path.Combine(_root, "loop"), real);

        var expected = TestSizes.Allocated(Path.Combine(real, "a.bin")) + TestSizes.Allocated(hidden);
        Assert.Equal(expected, DirectorySizeWalker.Measure(real, Deep, 100));
        Assert.Equal(expected, DirectorySizeWalker.Measure(_root, Deep, 100));

        File.SetAttributes(hidden, FileAttributes.Normal);
        Directory.Delete(Path.Combine(_root, "loop"));
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, ref ushort input, int inputSize,
        IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
