using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Cleanup;

public static partial class RegistryBackupService
{
    /// <summary>
    /// Same-day rerun gets a time suffix rather than overwriting the first backup of the day.
    /// <paramref name="collisionSuffix"/> is the actual guarantee against two categories landing on the
    /// same name in the same minute, the caller supplies it only after
    /// <see cref="FileMode.CreateNew"/> has already proven the un-suffixed name is taken.
    /// </summary>
    internal static string BuildBackupPath(
        string backupFolder, DateTime? now = null, int? collisionSuffix = null, string? filePrefix = null)
    {
        var prefix = filePrefix ?? FilePrefix;
        var moment = now ?? DateTime.Now;
        var date = moment.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

        if (collisionSuffix is { } n)
        {
            var time = moment.ToString("HH-mm", CultureInfo.InvariantCulture);
            return Path.Combine(backupFolder, $"{prefix}{date} {time} ({n}).reg");
        }

        // The plain name sorts first, so reusing it after a prune freed it would hand the newest backup of the
        // day to the next prune. It is only used while the day has no backup at all.
        var basePath = Path.Combine(backupFolder, $"{prefix}{date}.reg");
        if (!File.Exists(basePath) && !HasBackupForDate(backupFolder, date, prefix)
            && !RegistryMachineBackup.FolderExists(Path.GetFileName(basePath)))
            return basePath;

        var timeOnly = moment.ToString("HH-mm", CultureInfo.InvariantCulture);
        return Path.Combine(backupFolder, $"{prefix}{date} {timeOnly}.reg");
    }

    private static bool HasBackupForDate(string backupFolder, string date, string prefix)
    {
        try
        {
            return Directory.Exists(backupFolder)
                && Directory.EnumerateFiles(backupFolder, $"{prefix}{date}*.reg").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>The moment a backup file name stands for: its date, the time when the name carries one
    /// (a day's first backup has none and sorts before the later ones of that day), and the collision
    /// suffix. Null when the name does not follow <see cref="BuildBackupPath"/>'s shapes. Both series (the registry
    /// cleanup's and the change backups') are read.</summary>
    internal static (DateTime Moment, int Suffix)? BackupMoment(string fileName)
    {
        var match = BackupNamePattern().Match(fileName);
        if (!match.Success)
            return null;

        var timeText = match.Groups["time"].Success ? match.Groups["time"].Value : "00-00";
        if (!DateTime.TryParseExact(
                match.Groups["date"].Value + " " + timeText, "dd.MM.yyyy HH-mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var moment))
        {
            return null;
        }

        var suffix = match.Groups["n"].Success ? int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture) : 0;
        return (moment, suffix);
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"^ultimate updater registry (?:change )?backup (?<date>\d{2}\.\d{2}\.\d{4})(?: (?<time>\d{2}-\d{2}))?(?: \((?<n>\d{1,4})\))?\.reg$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex BackupNamePattern();

    /// <summary>Prunes one series only: the files that start with <paramref name="filePrefix"/> (the registry
    /// cleanup's when null). The other series keeps its own count.</summary>
    internal static void PruneOldBackups(
        string backupFolder, int retentionCount, LoggingService logging, string? filePrefix = null)
    {
        if (retentionCount <= 0)
            return;

        try
        {
            // Newest first by the moment in the file name, never by file times: a copied or restored backup
            // folder resets creation times and would make the newest backup look like the oldest. A name
            // that carries no readable moment counts as newest, so it is never pruned first.
            var backups = Directory.EnumerateFiles(backupFolder, $"{filePrefix ?? FilePrefix}*.reg")
                .Select(path => new FileInfo(path))
                .OrderByDescending(f => BackupMoment(f.Name) ?? (DateTime.MaxValue, int.MaxValue))
                .ToList();

            foreach (var stale in backups.Skip(retentionCount))
            {
                if (!TryDeleteInsideFolder(stale.FullName, backupFolder))
                    logging.Warn($"Registry cleanup: left old backup '{stale.FullName}' in place, it no longer resolves inside the backup folder.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logging.Warn($"Registry cleanup: could not prune old backups in '{backupFolder}': {ex.Message}");
        }
    }

    /// <summary>
    /// True only when <paramref name="handle"/>'s own resolved path sits directly inside
    /// <paramref name="expectedFolder"/>. <c>GetFinalPathNameByHandleW</c> asks Windows where the handle
    /// ACTUALLY points, following any reparse point on the way there the same way the write that produced
    /// the handle already did, so this proves the same thing a text-based path check never can: not what
    /// the caller believes it wrote to, but where the bytes really are. Pure translation of that one Win32
    /// answer plus a normalized string compare, so a real junction in a temp tree can prove this directly.
    /// </summary>
    internal static bool WrittenFileLandedInExpectedFolder(SafeFileHandle handle, string expectedFolder)
    {
        var actualPath = TryGetFinalPath(handle);
        if (actualPath is null)
            return false;

        var actualFolder = Path.GetDirectoryName(actualPath);
        if (actualFolder is null)
            return false;

        string expectedFull;
        try
        {
            expectedFull = Path.GetFullPath(expectedFolder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return TrimTrailingSeparator(actualFolder).Equals(TrimTrailingSeparator(expectedFull), StringComparison.OrdinalIgnoreCase);
    }

    private static string TrimTrailingSeparator(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// <c>GetFinalPathNameByHandleW</c> defaults to the <c>\\?\</c>-prefixed DOS form; stripped here so the
    /// result compares directly against <see cref="Path.GetFullPath"/>'s own output, which never carries it.
    /// </summary>
    internal static string? TryGetFinalPath(SafeFileHandle handle)
    {
        var path = VerifiedDelete.FinalPathOf(handle);
        return path is not null && path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    /// <summary>Pure so the boundary itself is unit-testable without touching the real filesystem.</summary>
    internal static bool IsWithinUserProfile(string backupFolder, string? userProfile = null)
    {
        if (string.IsNullOrWhiteSpace(backupFolder))
            return false;

        string full;
        try
        {
            full = Path.GetFullPath(backupFolder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var profile = Path.GetFullPath(userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        return full.Equals(profile, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Deletes one old backup by HANDLE, never by path. This runs elevated in a folder the unelevated user
    /// owns: between the enumeration and a path-based delete, that folder could be swapped for a junction
    /// (or an object-manager link) and the elevated delete would land on any file the link names. The file
    /// is opened without following a reparse point at its leaf, its resolved path is checked to still sit
    /// directly inside <paramref name="expectedFolder"/>, and only then is that same handle marked for
    /// deletion. Anything else leaves the file alone.
    /// </summary>
    internal static bool TryDeleteInsideFolder(string path, string expectedFolder)
    {
        using var handle = CleanupNative.CreateFileW(
            path, DeleteAccess | FileReadAttributes, FileShareReadWriteDelete, IntPtr.Zero,
            OpenExisting, FileFlagOpenReparsePoint | FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            return false;

        if (!WrittenFileLandedInExpectedFolder(handle, expectedFolder))
            return false;

        return SetDeleteOnClose(handle, true);
    }

    /// <summary>Sets or clears the delete-pending state of the file behind <paramref name="handle"/>,
    /// which needs DELETE access. Clearing it before the handle closes keeps the file.</summary>
    private static bool SetDeleteOnClose(SafeFileHandle handle, bool delete)
    {
        var disposition = new FileDispositionInfo { DeleteFile = delete ? (byte)1 : (byte)0 };
        return SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disposition, (uint)Marshal.SizeOf<FileDispositionInfo>());
    }

    private const uint DeleteAccess = 0x00010000;
    private const uint GenericWrite = 0x40000000;
    private const uint CreateNew = 1;
    private const uint FileAttributeNormal = 0x00000080;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileShareReadWriteDelete = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const int FileDispositionInfoClass = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo
    {
        public byte DeleteFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile, int fileInformationClass, ref FileDispositionInfo lpFileInformation, uint dwBufferSize);
}
