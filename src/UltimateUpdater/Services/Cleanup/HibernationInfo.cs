using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>What the hibernation row shows: whether hibernation is switched on and how big the file is.</summary>
internal readonly record struct HibernationState(bool Enabled, long Bytes)
{
    /// <summary>Hibernation counts as off when the setting says so or when no file is left.</summary>
    public bool IsOff => !Enabled;
}

/// <summary>
/// Reads the state of the hibernation file (<c>hiberfil.sys</c>) without changing anything. The size comes from the
/// directory entry (<c>FindFirstFileExW</c>): while the system holds the file open, the usual attribute and
/// <see cref="FileInfo"/> reads fail with a sharing violation, as they do for the page file, but the directory entry
/// stays readable for an unelevated process. Switching hibernation is the elevated worker's job
/// (<see cref="HibernationWorker"/>).
/// </summary>
internal static class HibernationInfo
{
    private const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Power";

    /// <summary>Test seam: replaces the whole read.</summary>
    internal static readonly AsyncLocal<Func<HibernationState>?> ReadForTest = new();

    /// <summary>The current state; never throws, an unreadable value is off and empty.</summary>
    internal static HibernationState Read()
    {
        if (ReadForTest.Value is { } fake)
            return fake();

        var bytes = FileSize(HibernationFilePath());
        var enabled = IsEnabled() ?? bytes > 0;
        return new HibernationState(enabled, bytes);
    }

    /// <summary>The system drive's <c>hiberfil.sys</c>; the file only ever lives in the root of that drive.</summary>
    internal static string HibernationFilePath()
    {
        var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System));
        return Path.Combine(string.IsNullOrEmpty(root) ? @"C:\" : root, "hiberfil.sys");
    }

    /// <summary>The <c>HibernateEnabled</c> value (read only); null when it cannot be read.</summary>
    private static bool? IsEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PowerKey, writable: false);
            return key?.GetValue("HibernateEnabled") is int value ? value != 0 : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>The size of one file from its directory entry; 0 when it is missing or cannot be read.</summary>
    internal static long FileSize(string path)
    {
        var handle = FindFirstFileExW(path, FindExInfoBasic, out var data, FindExSearchNameMatch, IntPtr.Zero, 0);
        if (handle == InvalidHandle)
            return 0;

        try
        {
            return ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
        }
        finally
        {
            FindClose(handle);
        }
    }

    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindData
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr FindFirstFileExW(
        string fileName, int infoLevel, out Win32FindData findData, int searchOp, IntPtr searchFilter, int additionalFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);
}
