using System.Runtime.InteropServices;
using System.Text;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

[Trait("Layer", "Integration")]
public class CustomCleanupPathValidatorDiskTests
{
    private const string LongFolderName = "A long directory name for cleanup";

    [Fact]
    public void Junction_in_ancestry_is_refused()
    {
        using var temp = new TemporaryTree();
        var target = Directory.CreateDirectory(Path.Combine(temp.Root, "target"));
        Directory.CreateDirectory(Path.Combine(target.FullName, "child"));
        var link = Path.Combine(temp.Root, "junction");
        TestLinks.CreateJunction(link, target.FullName);
        Assert.Equal("CustomTaskPathHasLink", Check(Path.Combine(link, "child")).ReasonKey);
    }

    [DirectorySymlinkFact]
    public void Symlinked_leaf_is_refused()
    {
        using var temp = new TemporaryTree();
        var target = Directory.CreateDirectory(Path.Combine(temp.Root, "target"));
        var link = Path.Combine(temp.Root, "link");
        Directory.CreateSymbolicLink(link, target.FullName);
        Assert.Equal("CustomTaskPathHasLink", Check(link).ReasonKey);
    }

    [ShortDirectoryNameFact]
    public void Short_name_is_expanded()
    {
        using var temp = new TemporaryTree();
        var target = Directory.CreateDirectory(Path.Combine(temp.Root, LongFolderName));
        var shortPath = GetShortPath(target.FullName);
        Assert.False(string.Equals(Path.GetFileName(shortPath), target.Name, StringComparison.OrdinalIgnoreCase));
        var result = Check(shortPath);
        Assert.True(result.Allowed, result.ReasonKey);
        Assert.Equal(target.FullName, result.NormalizedPath, ignoreCase: true);
    }

    private static string GetShortPath(string path)
    {
        var buffer = new StringBuilder(1024);
        var length = GetShortPathNameW(path, buffer, (uint)buffer.Capacity);
        if (length == 0 || length >= buffer.Capacity)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return buffer.ToString();
    }

    private static CustomPathVerdict Check(string path) => CustomCleanupPathValidator.Validate(path, CustomPathRole.Source);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string path, StringBuilder buffer, uint size);

    public sealed class DirectorySymlinkFactAttribute : FactAttribute
    {
        private static readonly Lazy<string?> SkipReason = new(() =>
        {
            using var temp = new TemporaryTree();
            var target = Directory.CreateDirectory(Path.Combine(temp.Root, "target"));
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(temp.Root, "link"), target.FullName);
                return null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException ||
                                       ex is IOException && (ex.HResult & 0xFFFF) is 1 or 5 or 50 or 1314)
            {
                return "This account or temporary volume does not support creating directory symlinks.";
            }
        });

        public DirectorySymlinkFactAttribute() => Skip = SkipReason.Value;
    }

    public sealed class ShortDirectoryNameFactAttribute : FactAttribute
    {
        private static readonly Lazy<string?> SkipReason = new(() =>
        {
            using var temp = new TemporaryTree();
            var target = Directory.CreateDirectory(Path.Combine(temp.Root, LongFolderName));
            var shortName = Path.GetFileName(GetShortPath(target.FullName));
            return string.Equals(shortName, target.Name, StringComparison.OrdinalIgnoreCase)
                ? "The temporary volume does not create 8.3 directory aliases." : null;
        });

        public ShortDirectoryNameFactAttribute() => Skip = SkipReason.Value;
    }

    private sealed class TemporaryTree : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("CustomCleanupTest").FullName;
        /// <summary>Removes the links first (a recursive delete is refused on a junction), then the tree; leftovers in the temp folder never fail a test.</summary>
        public void Dispose()
        {
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(Root))
                    if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                        Directory.Delete(entry);
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
