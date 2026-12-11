using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Tests;

/// <summary>
/// What the file system itself says a planted file takes up on the drive, read with
/// <c>FILE_STANDARD_INFO.AllocationSize</c> (never a cluster rounding worked out here: a small file kept in
/// the folder record on NTFS reports 0, a compressed one its compressed size). The size measuring and the
/// freed-space count both use this unit, so a test that plants files states its expected size through it.
/// </summary>
internal static class TestSizes
{
    private const int FileStandardInfoClass = 1;
    private const uint ReadAttributes = 0x80;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;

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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file, int informationClass, out FileStandardInfo info, uint bufferSize);

    private static FileStandardInfo Info(string file)
    {
        using var handle = CreateFileW(
            file, ReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, FlagBackupSemantics | FlagOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new IOException("Cannot open " + file, Marshal.GetLastWin32Error());

        if (!GetFileInformationByHandleEx(handle, FileStandardInfoClass, out var info, (uint)Marshal.SizeOf<FileStandardInfo>()))
            throw new IOException("Cannot read the size of " + file, Marshal.GetLastWin32Error());

        return info;
    }

    /// <summary>The space the file occupies on the drive, whatever its other names.</summary>
    internal static long Allocated(string file) => Info(file).AllocationSize;

    /// <summary>The number of names the file has.</summary>
    internal static uint Links(string file) => Info(file).NumberOfLinks;

    /// <summary>
    /// The space every file below <paramref name="directory"/> takes up, as a clean frees it: a file with a
    /// second name counts 0, folders that are links are not entered.
    /// </summary>
    internal static long AllocatedUnder(string directory)
    {
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            var info = Info(file);
            total += info.NumberOfLinks > 1 ? 0 : info.AllocationSize;
        }

        foreach (var sub in Directory.EnumerateDirectories(directory))
            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0)
                total += AllocatedUnder(sub);

        return total;
    }
}
