using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static UltimateUpdater.Services.Cleanup.CleanupNative;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Deletes a file or an empty directory through a handle that was opened and checked first, never by a
/// path that is resolved a second time. A path-based delete re-walks every ancestor, so a folder below the
/// locked cleanup root that is swapped for a junction after the listing would send an elevated delete
/// outside the root. Here the object is opened without following a final link, its final path must lie
/// inside the root's own final path, and the delete goes through that same handle.
/// </summary>
internal static class VerifiedDelete
{
    internal enum Outcome
    {
        Deleted,

        /// <summary>Nothing at the path any more: neither deleted by us nor a failure.</summary>
        Vanished,

        /// <summary>Found, but outside the root or a link; left alone.</summary>
        Refused,

        /// <summary>Only from <see cref="CheckFile"/>: the file is inside the root and may be handed on.</summary>
        Cleared,

        /// <summary>Found and inside the root, but younger than the age limit the caller asked for (or its
        /// time stamps could not be trusted); left alone, neither deleted nor a failure.</summary>
        TooNew,
    }

    private const uint Delete = 0x00010000;
    private const uint FileReadAttributes = 0x80;
    private const uint FileWriteAttributes = 0x100;
    private const uint ShareAll = 0x7; // read | write | delete: the same sharing File.Delete asks for
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const uint AttributeReadOnly = 0x1;
    private const uint AttributeDirectory = 0x10;
    private const uint AttributeNormal = 0x80;
    private const uint AttributeReparsePoint = 0x400;

    private const int FileBasicInfoClass = 0;
    private const int FileStandardInfoClass = 1;
    private const int FileDispositionInfoClass = 4;
    private const int FileDispositionInfoExClass = 21;

    private const uint DispositionDelete = 0x1;
    private const uint DispositionPosixSemantics = 0x2;
    // Without it a read-only file fails the delete, and the handle has no write access to clear the flag.
    private const uint DispositionIgnoreReadOnly = 0x10;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorInvalidFunction = 1;
    private const int ErrorNotSupported = 50;
    private const int ErrorInvalidParameter = 87;

    /// <summary>Only the read-only bit goes; hidden, system and the other flags stay as they were. The Normal
    /// value is the "no attribute" spelling the call needs when nothing else is left.</summary>
    internal static uint WithoutReadOnly(uint attributes)
    {
        var remaining = attributes & ~AttributeReadOnly;
        return remaining == 0 ? AttributeNormal : remaining;
    }

    /// <summary>The Ex disposition call is unavailable on this volume or build (FAT and exFAT, old
    /// Windows): only then is the older call tried. Any other failure stays a failure.</summary>
    internal static bool ShouldFallBack(int win32Error) =>
        win32Error is ErrorInvalidParameter or ErrorNotSupported or ErrorInvalidFunction;

    /// <summary>The root's own final path (as a handle reports it) in the form
    /// <see cref="IsInsideRoot"/> compares against, or null when it cannot be read.</summary>
    internal static string? FinalPathOf(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(512);
        while (true)
        {
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0)
                return null;

            if (length < buffer.Capacity)
                return buffer.ToString();

            buffer.Capacity = (int)length + 1;
        }
    }

    /// <summary>True when <paramref name="finalPath"/> lies strictly below <paramref name="rootFinalPath"/>.</summary>
    internal static bool IsInsideRoot(string rootFinalPath, string finalPath)
    {
        var root = rootFinalPath.TrimEnd('\\') + "\\";
        return finalPath.Length > root.Length && finalPath.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Volume serial and file index of the object behind a handle: the identity two different
    /// spellings of one directory (8.3 name, other casing) share.</summary>
    internal static bool TryGetIdentity(SafeFileHandle handle, out (uint VolumeSerial, ulong FileIndex) identity)
    {
        identity = default;
        if (!GetFileInformationByHandle(handle, out var info))
            return false;

        identity = (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        return true;
    }

    /// <summary>Only the check, for the recycle-bin route that deletes through the shell afterwards:
    /// Cleared, Vanished or Refused. <paramref name="size"/> is what the removal frees, by the same rule
    /// as <see cref="TryDeleteFile"/>, so both routes report one figure for one file.</summary>
    internal static Outcome CheckFile(
        string rootFinalPath, string file, out long size, DateTime? youngerThanUtc = null)
    {
        size = 0;
        using var handle = OpenChecked(
            rootFinalPath, file, expectDirectory: false, writeAttributes: false, youngerThanUtc, out var outcome);
        if (handle is null)
            return outcome;

        size = FreedBytes(handle);
        return Outcome.Cleared;
    }

    /// <summary>What deleting the file behind the handle gives back: the space it occupies on disk (a
    /// compressed or sparse file occupies less than its length), and nothing while another name still
    /// keeps the data reachable.</summary>
    internal static long FreedBytes(SafeFileHandle handle) =>
        GetFileInformationByHandleEx(handle, FileStandardInfoClass, out FileStandardInfo standard, (uint)Marshal.SizeOf<FileStandardInfo>())
            ? standard.NumberOfLinks > 1 ? 0 : standard.AllocationSize
            : 0;

    /// <summary>What deleting the named file would give back (<see cref="FreedBytes"/>: allocation, 0 with a
    /// second name), for a single file that is not part of a folder listing. 0 when it cannot be read.</summary>
    internal static long FreedBytesOf(string file)
    {
        string extended;
        try
        {
            extended = ToExtendedPath(file);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return 0;
        }

        using var handle = CreateFileW(extended, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting,
            FlagOpenReparsePoint | FlagBackupSemantics, IntPtr.Zero);
        return handle.IsInvalid ? 0 : FreedBytes(handle);
    }

    /// <summary>True when no other name keeps the file's data, by the same rule <see cref="FreedBytes"/>
    /// applies. False when the file cannot be read, so an unknown file is never credited.</summary>
    internal static bool HasSingleLink(string file)
    {
        string extended;
        try
        {
            extended = ToExtendedPath(file);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        using var handle = CreateFileW(extended, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting,
            FlagOpenReparsePoint | FlagBackupSemantics, IntPtr.Zero);
        return !handle.IsInvalid
            && GetFileInformationByHandleEx(handle, FileStandardInfoClass, out FileStandardInfo standard, (uint)Marshal.SizeOf<FileStandardInfo>())
            && standard.NumberOfLinks == 1;
    }

    /// <summary>True when another name keeps the file's data (a link count above one), so removing this name
    /// frees nothing: the measuring side of <see cref="FreedBytes"/>. False when the file cannot be read, so
    /// a measurement keeps the size it has instead of losing it.</summary>
    internal static bool IsHardLinked(string file)
    {
        string extended;
        try
        {
            extended = ToExtendedPath(file);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        using var handle = CreateFileW(extended, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting,
            FlagOpenReparsePoint | FlagBackupSemantics, IntPtr.Zero);
        return !handle.IsInvalid
            && GetFileInformationByHandleEx(handle, FileStandardInfoClass, out FileStandardInfo standard, (uint)Marshal.SizeOf<FileStandardInfo>())
            && standard.NumberOfLinks > 1;
    }

    /// <summary>Deletes one file. Throws IOException or UnauthorizedAccessException when the file is in use
    /// or not ours to delete, exactly where the path-based delete did.</summary>
    internal static Outcome TryDeleteFile(
        string rootFinalPath, string file, out long size, DateTime? youngerThanUtc = null)
    {
        return DeleteCore(rootFinalPath, file, expectDirectory: false, out size, writeAttributes: false, youngerThanUtc);
    }

    /// <summary>Deletes the exact file already pinned by the caller, including after a copy or archive.</summary>
    internal static Outcome TryDeletePinnedFile(
        string rootFinalPath, string path, SafeFileHandle handle, out long size)
    {
        size = 0;
        if (FinalPathOf(handle) is not { } finalPath || !IsInsideRoot(rootFinalPath, finalPath)
            || !GetFileInformationByHandle(handle, out var info)
            || (info.FileAttributes & (AttributeReparsePoint | AttributeDirectory)) != 0)
            return Outcome.Refused;

        size = FreedBytes(handle);
        var error = TrySetPosixDisposition(handle);
        if (error == 0)
            return Outcome.Deleted;
        if (!ShouldFallBack(error))
            throw ExceptionFor(error, path);

        return SetLegacyDisposition(handle, path);
    }

    /// <summary>Deletes one directory that must be empty; a directory with content fails like a
    /// non-recursive <see cref="Directory.Delete(string, bool)"/>.</summary>
    internal static Outcome TryDeleteEmptyDirectory(
        string rootFinalPath, string directory, DateTime? youngerThanUtc = null) =>
        DeleteCore(rootFinalPath, directory, expectDirectory: true, out _, writeAttributes: false, youngerThanUtc);

    /// <summary>Removes a link itself (a junction, a directory symlink or a file symlink) without ever entering
    /// or following it: the object is opened as the link, must carry the reparse flag and must lie inside the
    /// root by its own final path. A real folder or file swapped in meanwhile is refused.</summary>
    internal static Outcome TryDeleteLink(string rootFinalPath, string path) =>
        DeleteCore(rootFinalPath, path, expectDirectory: false, out _, writeAttributes: false, youngerThanUtc: null, expectLink: true);

    private static Outcome DeleteCore(
        string rootFinalPath, string path, bool expectDirectory, out long size, bool writeAttributes,
        DateTime? youngerThanUtc, bool expectLink = false)
    {
        size = 0;
        using var handle = OpenChecked(
            rootFinalPath, path, expectDirectory, writeAttributes, youngerThanUtc, out var outcome, expectLink);
        if (handle is null)
            return outcome;

        if (!expectDirectory && !expectLink)
            size = FreedBytes(handle);

        if (!writeAttributes)
        {
            var error = TrySetPosixDisposition(handle);
            if (error == 0)
                return Outcome.Deleted;

            if (!ShouldFallBack(error))
                throw ExceptionFor(error, path);

            // Reopen with write access: the old call needs it to clear the read-only attribute first. The
            // reopen runs the same checks again, so nothing verified earlier is trusted.
            handle.Dispose();
            return DeleteCore(rootFinalPath, path, expectDirectory, out size, writeAttributes: true, youngerThanUtc, expectLink);
        }

        return SetLegacyDisposition(handle, path);
    }

    private static int TrySetPosixDisposition(SafeFileHandle handle)
    {
        var flags = new FileDispositionInfoEx
        {
            Flags = DispositionDelete | DispositionPosixSemantics | DispositionIgnoreReadOnly,
        };
        return SetFileInformationByHandle(handle, FileDispositionInfoExClass, ref flags, (uint)Marshal.SizeOf<FileDispositionInfoEx>())
            ? 0 : Marshal.GetLastWin32Error();
    }

    private static Outcome SetLegacyDisposition(SafeFileHandle handle, string path)
    {
        if (GetFileInformationByHandle(handle, out var info) && (info.FileAttributes & AttributeReadOnly) != 0)
        {
            var basic = new FileBasicInfo { FileAttributes = WithoutReadOnly(info.FileAttributes) };
            if (!SetFileInformationByHandle(handle, FileBasicInfoClass, ref basic, (uint)Marshal.SizeOf<FileBasicInfo>()))
                throw ExceptionFor(Marshal.GetLastWin32Error(), path);
        }

        var legacy = new FileDispositionInfo { DeleteFile = 1 };
        if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref legacy, (uint)Marshal.SizeOf<FileDispositionInfo>()))
            throw ExceptionFor(Marshal.GetLastWin32Error(), path);

        return Outcome.Deleted;
    }

    /// <summary>Opens the object without following a final link and checks it. Null means
    /// <paramref name="outcome"/> says why (vanished or refused); a handle means it is cleared to delete.</summary>
    private static SafeFileHandle? OpenChecked(
        string rootFinalPath, string path, bool expectDirectory, bool writeAttributes, DateTime? youngerThanUtc,
        out Outcome outcome, bool expectLink = false)
    {
        string extended;
        try
        {
            extended = ToExtendedPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            outcome = Outcome.Refused;
            return null;
        }

        var access = Delete | FileReadAttributes | (writeAttributes ? FileWriteAttributes : 0);
        var handle = CreateFileW(extended, access, ShareAll, IntPtr.Zero, OpenExisting,
            FlagOpenReparsePoint | FlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error is ErrorFileNotFound or ErrorPathNotFound)
            {
                outcome = Outcome.Vanished;
                return null;
            }

            throw ExceptionFor(error, path);
        }

        var finalPath = FinalPathOf(handle);
        if (finalPath is null
            || !IsInsideRoot(rootFinalPath, finalPath)
            || !GetFileInformationByHandle(handle, out var info)
            || ((info.FileAttributes & AttributeReparsePoint) != 0) != expectLink
            || (!expectLink && ((info.FileAttributes & AttributeDirectory) != 0) != expectDirectory))
        {
            handle.Dispose();
            outcome = Outcome.Refused;
            return null;
        }

        // Judged on the opened object itself, so a file rewritten between the listing and now is seen as
        // the new file it is. An unreadable or impossible time stamp counts as young: when unsure, keep.
        if (youngerThanUtc is { } cutoff && IsTooNew(info, expectDirectory, cutoff))
        {
            handle.Dispose();
            outcome = Outcome.TooNew;
            return null;
        }

        outcome = Outcome.Deleted;
        return handle; // outcome is only read when the handle is null
    }

    /// <summary>True when the object was created or written after <paramref name="cutoffUtc"/>. A file counts
    /// by the newer of both stamps (an extracted archive keeps its old write time but has a new creation
    /// time); a folder only by its creation, because its write time moves whenever an entry in it is removed,
    /// including by the very run that is emptying it. A stamp that is zero, negative or in the future is not
    /// trusted and reads as young.</summary>
    internal static bool IsTooNew(ByHandleFileInformation info, bool isDirectory, DateTime cutoffUtc)
    {
        var creation = ToUtc(info.CreationTimeHigh, info.CreationTimeLow);
        if (creation is null || creation.Value > cutoffUtc)
            return true;

        if (isDirectory)
            return false;

        var write = ToUtc(info.LastWriteTimeHigh, info.LastWriteTimeLow);
        return write is null || write.Value > cutoffUtc;
    }

    private static DateTime? ToUtc(uint high, uint low)
    {
        var ticks = ((long)high << 32) | low;
        if (ticks <= 0)
            return null;

        try
        {
            return DateTime.FromFileTimeUtc(ticks);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    internal static string ToExtendedPath(string path)
    {
        // GetFullPath strips trailing dots and spaces from every segment, so "x." would open "x" (or a
        // sibling's content). A path that is already clean is used exactly as listed.
        var full = NeedsNormalizing(path) ? Path.GetFullPath(path) : path;
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
            return full;

        return full.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + full[2..]
            : @"\\?\" + full;
    }

    /// <summary>True unless the path is fully qualified and already in canonical shape (backslashes only, no
    /// "." or ".." segment, no doubled separator, no NUL), so it can be handed to the OS exactly as listed.</summary>
    private static bool NeedsNormalizing(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('/') || path.Contains('\0'))
            return true;

        var body = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? path[2..]
            : path;
        if (body.Contains(@"\\", StringComparison.Ordinal))
            return true;

        foreach (var segment in body.Split('\\'))
        {
            if (segment is "." or "..")
                return true;
        }

        return false;
    }

    private static Exception ExceptionFor(int error, string path)
    {
        var message = $"{new Win32Exception(error).Message} ('{path}')";
        return error == ErrorAccessDenied
            ? new UnauthorizedAccessException(message)
            : new IOException(message, unchecked((int)(0x80070000 | (uint)(error & 0xFFFF))));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoEx
    {
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo
    {
        public byte DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
        public uint Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
        public ushort Padding;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile, int informationClass, out FileStandardInfo info, uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile, int informationClass, ref FileDispositionInfoEx info, uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile, int informationClass, ref FileDispositionInfo info, uint bufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile, int informationClass, ref FileBasicInfo info, uint bufferSize);
}
