using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>What one file takes up on the drive (<see cref="Allocated"/>, the unit
/// <see cref="VerifiedDelete"/> reports as freed) and how long its content is (<see cref="Logical"/>).</summary>
internal readonly record struct ListedSize(long Allocated, long Logical);

/// <summary>One file of a folder listing: its name, sizes and last write time (UTC).</summary>
internal readonly record struct ListedEntry(string Name, long Allocated, long Logical, DateTime LastWriteUtc);

/// <summary>
/// The files of one folder with their allocated size, read from the folder's own listing: the folder is opened
/// no handle per file. By default a file that occupies space gets one more handle, for its link count: a file with a
/// second name frees nothing when one name goes, so it counts 0, exactly as <see cref="VerifiedDelete"/> does. A
/// caller walking a big tree passes <see cref="ScanLinkCheckFloorBytes"/> as the floor: that handle per file made
/// a scan of hundreds of thousands of cache files many times slower than the listing itself, so only files at or
/// above the floor (few handles, almost all bytes) get the check and smaller ones count their plain allocation.
/// The folder is opened as itself (a link is not followed), and a folder that cannot be opened lists nothing.
/// </summary>
internal static class AllocatedSizeListing
{
    /// <summary>The size from which a big-tree scan still asks a file for its link count (1 MB): a smaller file
    /// counts its plain allocation, so the error a hardlinked small file adds stays small.</summary>
    internal const long ScanLinkCheckFloorBytes = 1024 * 1024;

    private const uint ListDirectory = 0x1;
    private const uint Synchronize = 0x00100000;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const int FileFullDirectoryInfoClass = 14;
    private const int FileFullDirectoryRestartInfoClass = 15;
    private const uint DirectoryAttribute = 0x10;

    // FILE_FULL_DIR_INFO: NextEntryOffset(4) FileIndex(4) four FILETIMEs(32: creation, access, write, change) EndOfFile(8) AllocationSize(8)
    // FileAttributes(4) FileNameLength(4) EaSize(4) FileName.
    private const int LastWriteOffset = 24;
    private const int EndOfFileOffset = 40;
    private const int NoMoreFiles = 18;
    private const int AllocationSizeOffset = 48;
    private const int AttributesOffset = 56;
    private const int NameLengthOffset = 60;
    private const int NameOffset = 68;

    private const int BufferBytes = 64 * 1024;

    /// <summary>The files directly inside <paramref name="directory"/> (no folder, no link target), hidden and
    /// system ones included.</summary>
    internal static IEnumerable<ListedSize> Files(string directory) =>
        Entries(directory, onError: null).Select(entry => new ListedSize(entry.Allocated, entry.Logical));

    /// <summary>The same listing with each file's name and last write time. <paramref name="onError"/> runs when
    /// the folder cannot be opened or the listing breaks part-way, for a caller that counts unreadable folders;
    /// what was listed before the break is kept. A file allocating less than <paramref name="linkCheckFloor"/>
    /// skips the per-file link check (a file with a second name then counts its full allocation); the default 0
    /// checks every file that holds space.</summary>
    internal static IEnumerable<ListedEntry> Entries(string directory, Action? onError, long linkCheckFloor = 0)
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
            onError?.Invoke();
            yield break;
        }

        using (handle)
        {
            var buffer = new byte[BufferBytes];
            var batch = new List<(string Name, long Allocated, long Logical, long WriteTime)>();
            var restart = true;
            var prefix = directory.TrimEnd('\\') + "\\";

            while (true)
            {
                batch.Clear();
                var more = ReadBatch(handle, buffer, restart, batch, out var unsupported, out var broke);
                restart = false;

                if (unsupported)
                {
                    // A file system that cannot give the listing with sizes: the plain lengths are the best it offers.
                    foreach (var entry in PlainEntries(directory, onError))
                        yield return entry;

                    yield break;
                }

                foreach (var (name, allocated, logical, writeTime) in batch)
                {
                    // A file that holds no space (a small one kept in the folder record, a cloud placeholder)
                    // frees nothing and needs no link check; nor does one below the caller's floor.
                    var linked = allocated > 0 && allocated >= linkCheckFloor && VerifiedDelete.IsHardLinked(prefix + name);
                    yield return new ListedEntry(name, linked ? 0 : allocated, logical, FromFileTime(writeTime));
                }

                if (broke)
                    onError?.Invoke();

                if (!more)
                    yield break;
            }
        }
    }

    private static DateTime FromFileTime(long fileTime)
    {
        // A zero or out of range stamp (never written) reads as the oldest date, never throws.
        return fileTime is > 0 and < 2650467743999999999L
            ? DateTime.FromFileTimeUtc(fileTime)
            : DateTime.FromFileTimeUtc(0);
    }

    private static IEnumerable<ListedEntry> PlainEntries(string directory, Action? onError)
    {
        List<FileInfo> files;
        try
        {
            files = new DirectoryInfo(directory).EnumerateFiles().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onError?.Invoke();
            yield break;
        }

        foreach (var file in files)
        {
            long length;
            DateTime written;
            try
            {
                length = file.Length;
                written = file.LastWriteTimeUtc;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            yield return new ListedEntry(file.Name, length, length, written);
        }
    }

    /// <summary>Reads the next block of entries; false when the listing is over (or broke).</summary>
    private static bool ReadBatch(
        SafeFileHandle handle, byte[] buffer, bool restart, List<(string Name, long Allocated, long Logical, long WriteTime)> into,
        out bool unsupported, out bool broke)
    {
        unsupported = false;
        broke = false;
        var ok = GetFileInformationByHandleEx(
            handle, restart ? FileFullDirectoryRestartInfoClass : FileFullDirectoryInfoClass, buffer, (uint)buffer.Length);
        if (!ok)
        {
            var error = Marshal.GetLastWin32Error();
            // Not "no more files": the volume cannot answer this class (a share, a filter driver) on the first call.
            unsupported = restart && error is 1 or 50 or 87;
            // ERROR_NO_MORE_FILES (18) is the normal end; anything else means the listing broke.
            broke = !unsupported && error != NoMoreFiles;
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
                    BinaryPrimitives.ReadInt64LittleEndian(span[EndOfFileOffset..]),
                    BinaryPrimitives.ReadInt64LittleEndian(span[LastWriteOffset..])));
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
