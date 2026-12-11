using System.IO;
using Microsoft.Win32.SafeHandles;
using static UltimateUpdater.Services.Cleanup.CleanupNative;

namespace UltimateUpdater.Services.Cleanup.LargeItems;

/// <summary>
/// A handle on the one file or folder about to go to the recycle bin. The shell takes a path, not a handle, so
/// the object cannot be locked for the call (a handle without FILE_SHARE_DELETE makes the shell's own rename
/// fail, proven live). The pin is therefore opened with full sharing: it proves, right before the call, that the
/// path holds the very plain file or folder that was listed (opened as itself, no reparse point, final path equal
/// to the path), and afterwards it tells where that object ended up. A swap inside the call is not prevented, but
/// it can never be reported as success: only an object that now sits in a recycle bin counts as recycled.
/// </summary>
internal sealed class LargeItemPin : IDisposable
{
    private const uint FileReadAttributes = 0x80;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const uint AttributeDirectory = 0x10;
    private const uint AttributeReparsePoint = 0x400;

    private readonly SafeFileHandle _handle;

    private LargeItemPin(SafeFileHandle handle) => _handle = handle;

    /// <summary>Opens the leaf as itself and proves it is the plain file or folder <paramref name="path"/> names.
    /// Null when it cannot be opened, is a link, is not of the expected kind or sits somewhere else.</summary>
    internal static LargeItemPin? TryOpen(string path, bool isFolder)
    {
        try
        {
            var handle = CreateFileW(VerifiedDelete.ToExtendedPath(path), FileReadAttributes, ShareAll, IntPtr.Zero,
                OpenExisting, FlagBackupSemantics | FlagOpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                return null;
            }

            if (!GetFileInformationByHandle(handle, out var info)
                || (info.FileAttributes & AttributeReparsePoint) != 0
                || ((info.FileAttributes & AttributeDirectory) != 0) != isFolder
                || !CleanupSafety.HandleIsAtPath(handle, path))
            {
                handle.Dispose();
                return null;
            }

            return new LargeItemPin(handle);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                                       or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>True unless the pinned object demonstrably did not land in a recycle bin. An unreadable final
    /// path (the object is gone for good, or delete-pending) leaves the shell's own answer standing.</summary>
    internal bool EndedUpInRecycleBin()
    {
        var finalPath = VerifiedDelete.FinalPathOf(_handle);
        return finalPath is null || IsInRecycleBin(finalPath);
    }

    /// <summary>Whether a final path lies below a volume's <c>$Recycle.Bin</c> folder.</summary>
    internal static bool IsInRecycleBin(string finalPath)
    {
        var path = finalPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? finalPath[4..] : finalPath;
        var segments = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 3 && segments[1].Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => _handle.Dispose();
}
