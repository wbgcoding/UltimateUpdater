using System.IO;
using System.Text;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The protected copy of the machine (HKLM) Uninstall keys a registry cleanup removed. The user's own backup file lies
/// in a folder the signed-in user can write, so a restore of machine keys must never take its values from there: a
/// same-user process could plant an entry whose uninstall command later runs elevated. The elevated cleanup therefore
/// keeps this second copy under <c>%ProgramData%\UltimateUpdater\registry-backups\&lt;backup name&gt;\machine.reg</c>,
/// in a folder only SYSTEM and Administrators can change (users may read it: the keys are world readable anyway),
/// created the way the driver backups are. The restore job carries only the backup NAME and key paths; the elevated
/// worker pins all three folder levels, reads this copy itself and restores only what it holds.
/// </summary>
internal static class RegistryMachineBackup
{
    internal const string Subfolder = "registry-backups";

    internal const string FileName = "machine.reg";

    /// <summary>A copy is a few Uninstall lists; anything larger is not one this code wrote.</summary>
    private const long MaxBytes = 32L * 1024 * 1024;

    internal enum ReadStatus
    {
        Ok,

        /// <summary>No copy exists (a backup made before the copy was kept, or a pruned one).</summary>
        Missing,

        /// <summary>A copy exists but is not the protected folder or file this code makes.</summary>
        Untrusted,
    }

    internal sealed record ReadResult(ReadStatus Status, IReadOnlyList<RestoreKeyDto> Keys);

    /// <summary>Test seam: a test process is no administrator and cannot write into, or delete, the protected folder
    /// it just made. The hook opens one folder for that (and the returned handle closes it again, so the ACL checks
    /// afterwards still see the exact protected ACL). Null in production.</summary>
    internal static Func<string, IDisposable?>? OpenForWriteForTest { get; set; }

    internal static string Root() => Path.Combine(
        DriverBackupStaging.ProgramDataRootOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "UltimateUpdater", Subfolder);

    /// <summary>The folder name for a backup file name (the name without its extension), or null when the name is not
    /// a registry backup name.</summary>
    internal static string? FolderNameFor(string? backupName) =>
        CleanupRestoreService.IsRegistryBackupName(backupName) ? Path.GetFileNameWithoutExtension(backupName) : null;

    /// <summary>
    /// Writes the protected copy for <paramref name="backupName"/> (elevated side). A folder of the same name is
    /// never replaced or deleted: it belongs to an earlier backup (whose file may be gone), and the writer picks a
    /// free name for a new backup (<see cref="FolderExists"/>). False, with the reason logged, when no protected copy
    /// could be made: the restore of machine keys is then refused for that backup, nothing else changes. Older copies
    /// beyond <paramref name="retention"/> are pruned.
    /// </summary>
    internal static bool Keep(string backupName, string text, int retention, LoggingService logging)
    {
        var folder = FolderNameFor(backupName);
        if (folder is null || string.IsNullOrEmpty(text))
            return false;

        try
        {
            var target = Path.Combine(Root(), folder);
            if (Directory.Exists(target))
            {
                logging.Warn("Registry cleanup: a folder of that name already exists in the protected backups; it was left as it is and no machine copy kept.");
                return false;
            }

            using var staging = DriverBackupStaging.PrepareStagingRoot(
                logging, Subfolder, usersCanRead: true, folderName: folder, label: "Registry cleanup");
            if (staging is null || !staging.IsStillSafe())
                return false;

            var file = Path.Combine(staging.BackupRoot, FileName);
            using (OpenForWriteForTest?.Invoke(staging.BackupRoot))
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UnicodeEncoding(false, true)))
            {
                writer.Write(text);
            }

            Prune(Root(), folder, retention, logging);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            logging.Warn($"Registry cleanup: the protected machine copy could not be written: {ex.Message}");
            return false;
        }
    }

    /// <summary>True when the protected backups already hold a folder under the name of this backup file, whatever
    /// is in it. A new backup must not take such a name: its restore would find the other backup's copy.</summary>
    internal static bool FolderExists(string? backupName) =>
        FolderNameFor(backupName) is { } folder && Directory.Exists(Path.Combine(Root(), folder));

    /// <summary>True when a protected copy exists for the backup (looked at without elevation; display only).</summary>
    internal static bool Exists(string backupName) =>
        FolderNameFor(backupName) is { } folder && File.Exists(Path.Combine(Root(), folder, FileName));

    /// <summary>
    /// The records of the protected copy as the app shows them (no elevation, nothing pinned): trustworthy because
    /// only an administrator can change the folder, and never what is written: the elevated worker reads it again
    /// itself (<see cref="ReadPinned"/>).
    /// </summary>
    internal static ReadResult ReadForDisplay(string backupName)
    {
        var folder = FolderNameFor(backupName);
        if (folder is null)
            return new ReadResult(ReadStatus.Missing, []);

        var file = Path.Combine(Root(), folder, FileName);
        return File.Exists(file) && !CleanupSafety.AncestryLeadsThroughLink(file) ? ParseFile(file) : new ReadResult(ReadStatus.Missing, []);
    }

    /// <summary>
    /// The records of the protected copy, read by the elevated worker: all three folder levels are held open and
    /// proven to be the protected administrator-only folders (a folder a plain user made first is never trusted),
    /// the file must be a plain file inside, and only machine (HKLM) records are returned.
    /// </summary>
    internal static ReadResult ReadPinned(string backupName, LoggingService logging)
    {
        var folder = FolderNameFor(backupName);
        if (folder is null)
            return new ReadResult(ReadStatus.Missing, []);

        var directory = Path.Combine(Root(), folder);
        if (!Directory.Exists(directory))
            return new ReadResult(ReadStatus.Missing, []);

        using var pins = DriverBackupStaging.PinMachineQuarantine(Root(), folder, logging, "Registry restore", usersCanRead: true);
        if (pins is null)
            return new ReadResult(ReadStatus.Untrusted, []);

        var file = Path.Combine(directory, FileName);
        if (!File.Exists(file))
            return new ReadResult(ReadStatus.Missing, []);

        return ParseFile(file);
    }

    private static ReadResult ParseFile(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > MaxBytes)
                return new ReadResult(ReadStatus.Untrusted, []);

            var text = Encoding.Unicode.GetString(File.ReadAllBytes(file)).TrimStart('\uFEFF');
            var parsed = RegistryRestoreParser.Parse(Lines(text));
            if (parsed is null)
                return new ReadResult(ReadStatus.Untrusted, []);

            return new ReadResult(
                ReadStatus.Ok, parsed.Keys.Where(k => k.KeyPath.StartsWith(@"HKLM\", StringComparison.Ordinal)).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new ReadResult(ReadStatus.Untrusted, []);
        }
    }

    private static IEnumerable<string> Lines(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    /// <summary>Removes the protected copies of the oldest backups beyond <paramref name="retention"/> (the one just
    /// written never goes). Only a folder with a backup name that is still the protected folder this code makes.</summary>
    private static void Prune(string root, string keepFolder, int retention, LoggingService logging)
    {
        try
        {
            var older = SafeEnumerate.Directories(root)
                .Select(d => (Dir: d, Name: Path.GetFileName(d), Moment: RegistryBackupService.BackupMoment(Path.GetFileName(d) + ".reg")))
                .Where(x => x.Moment is not null && !string.Equals(x.Name, keepFolder, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Moment!.Value.Moment)
                .ThenByDescending(x => x.Moment!.Value.Suffix)
                .ToList();

            foreach (var stale in older.Skip(Math.Max(1, retention) - 1))
            {
                if (CleanupSafety.AncestryLeadsThroughLink(stale.Dir) || !DriverBackupStaging.IsStillOurProtectedFolder(stale.Dir))
                    continue;

                using (OpenForWriteForTest?.Invoke(stale.Dir))
                    Directory.Delete(stale.Dir, recursive: true);
                logging.Info($"Registry cleanup: removed the old protected machine copy '{stale.Name}'.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logging.Warn($"Registry cleanup: could not prune the protected machine copies: {ex.Message}");
        }
    }
}
