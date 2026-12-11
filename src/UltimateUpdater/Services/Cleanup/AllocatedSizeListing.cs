using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>What one file takes up on the drive (<see cref="Allocated"/>, the unit
/// <see cref="VerifiedDelete"/> reports as freed) and how long its content is (<see cref="Logical"/>).</summary>
internal readonly record struct ListedSize(long Allocated, long Logical);

/// <summary>
/// The files of one folder with their allocated size, read from the folder's own listing: the folder is opened
/// once and <c>FileFullDirectoryInfo</c> hands back <c>AllocationSize</c> and <c>EndOfFile</c> for every entry,
/// no handle per file. Only a file that occupies space gets one more handle, for its link count: a file with a
/// second name frees nothing when one name goes, so it counts 0, exactly as <see cref="VerifiedDelete"/> does.
/// The folder is opened as itself (a link is not followed), and a folder that cannot be opened lists nothing.
/// </summary>
internal static class AllocatedSizeListing
{
    private const uint ListDirectory = 0x1;
    private const uint Synchronize = 0x00100000;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const int FileFullDirectoryInfoClass = 14;
    private const int FileFullDirectoryRestartInfoClass = 15;
    private const uint DirectoryAttribute = 0x10;

    // FILE_FULL_DIR_INFO: NextEntryOffset(4) FileIndex(4) four FILETIMEs(32) EndOfFile(8) AllocationSize(8)
    // FileAttributes(4) FileNameLength(4) EaSize(4) FileName.
    private const int EndOfFileOffset = 40;
    private const int AllocationSizeOffset = 48;
    private const int AttributesOffset = 56;
    private const int NameLengthOffset = 60;
    private const int NameOffset = 68;

    private const int BufferBytes = 64 * 1024;

    /// <summary>The files directly inside <paramref name="directory"/> (no folder, no link target), hidden and
    /// system ones included.</summary>
    internal static IEnumerable<ListedSize> Files(string directory)
    {
        SafeFileHandle? handle = null;

        try
        {
            var extended = VerifiedDelete.ToExtendedPath(directory);
            handle = CleanupNative.CreateFileW(
                extended, ListDirectory | Synchronize, ShareAll, IntPtr.Zero, OpenExisting,
                FlagBackupSemantics | FlagOpenReparsePoint, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            handle = null;
        }

        if (handle is null || handle.IsInvalid)
        {
            handle?.Dispose();
            yield break;
        }

        using (handle)
        {
            var buffer = new byte[BufferBytes];
            var batch = new List<(string Name, long Allocated, long Logical)>();
            var restart = true;
            var prefix = directory.TrimEnd('\\') + "\\";

            while (true)
            {
                batch.Clear();
                var more = ReadBatch(handle, buffer, restart, batch, out var unsupported);
                restart = false;

                if (unsupported)
                {
                    // A file system that cannot give the listing with sizes: the plain lengths are the best it offers.
                    foreach (var length in SafeEnumerate.FileLengths(directory))
                        yield return new ListedSize(length, length);

                    yield break;
                }

                foreach (var (name, allocated, logical) in batch)
                {
                    // A file that holds no space (a small one kept in the folder record, a cloud placeholder)
                    // frees nothing and needs no link check.
                    yield return new ListedSize(
                        allocated > 0 && VerifiedDelete.IsHardLinked(prefix + name) ? 0 : allocated, logical);
                }

                if (!more)
                    yield break;
            }
        }
    }

    /// <summary>Reads the next block of entries; false when the listing is over (or broke).</summary>
    private static bool ReadBatch(
        SafeFileHandle handle, byte[] buffer, bool restart, List<(string Name, long Allocated, long Logical)> into,
        out bool unsupported)
    {
        unsupported = false;
        var ok = GetFileInformationByHandleEx(
            handle, restart ? FileFullDirectoryRestartInfoClass : FileFullDirectoryInfoClass, buffer, (uint)buffer.Length);
        if (!ok)
        {
            var error = Marshal.GetLastWin32Error();
            // Not "no more files": the volume cannot answer this class (a share, a filter driver) on the first call.
            unsupported = restart && error is 1 or 50 or 87;
            return false;
        }

        var offset = 0;
        while (true)
        {
            var span = buffer.AsSpan(offset);
            var next = BinaryPrimitives.ReadUInt32LittleEndian(span);
            var attributes = BinaryPrimitives.ReadUInt32LittleEndian(span[AttributesOffset..]);
            if ((attributes & DirectoryAttribute) == 0)
            {
                var nameLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[NameLengthOffset..]);
                into.Add((
                    Encoding.Unicode.GetString(span.Slice(NameOffset, nameLength)),
                    BinaryPrimitives.ReadInt64LittleEndian(span[AllocationSizeOffset..]),
                    BinaryPrimitives.ReadInt64LittleEndian(span[EndOfFileOffset..])));
            }

            if (next == 0)
                return true;

            offset += (int)next;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile, int informationClass, byte[] buffer, uint bufferSize);
}
