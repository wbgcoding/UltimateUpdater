using System.IO;

namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    /// <summary>
    /// The recycle-bin option never applies to a target that needs elevation, even when the user has it
    /// switched on: a locked-down system location's files stay a permanent delete, no exceptions. Pulled
    /// out as its own pure function (no I/O) so the POLICY can be proven by a test without that test having
    /// to move a real file anywhere.
    /// </summary>
    public static bool ShouldUseRecycleBin(bool recycleInsteadOfDelete, bool targetNeedsElevation) =>
        recycleInsteadOfDelete && !targetNeedsElevation;

    /// <summary>
    /// True for anything at or below one of the target's excluded directories: the paths another target
    /// owns. Asked about files and about subdirectories alike, so an excluded folder is neither
    /// measured, emptied, nor removed by the target that merely contains it.
    /// </summary>
    private static bool IsExcluded(string path, IReadOnlyList<string> excluded)
    {
        foreach (var root in excluded)
        {
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Test seam: called with the directory each time <see cref="EnumerateFileDetails"/> starts walking
    /// one, so a test can prove a cleanup lists every directory once. Per async flow.</summary>
    internal static readonly AsyncLocal<Action<string>?> EnumerateFilesHookForTest = new();

    /// <summary>Test seam: called with a file's path right before it is opened for the verified delete, so
    /// a test can swap a folder below the locked root for a junction in the gap between listing and
    /// deleting. Per async flow.</summary>
    internal static readonly AsyncLocal<Action<string>?> BeforeFileDeleteForTest = new();

}
