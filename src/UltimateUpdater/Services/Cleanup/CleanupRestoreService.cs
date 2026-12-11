using System.IO;
using System.Text;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>What a registry restore would do today: the records to send, how many already exist again, and the
/// entry names the confirmation lists.</summary>
internal sealed record CleanupRestorePlan(
    IReadOnlyList<RestoreKeyDto> Keys, int AlreadyPresent, IReadOnlyList<string> Entries, int Deferred)
{
    /// <summary>What the confirmation counts: the program entries, or every key when none is a program entry.</summary>
    public int EntryCount => Entries.Count > 0 ? Entries.Count : Keys.Count;
}

/// <summary>
/// The app side of "restore from history" for a registry cleanup: finds the backup by NAME inside the configured
/// backup folder, parses it itself (unelevated), keeps only what <see cref="CleanupRestoreRules"/> allows and drops
/// what exists today. The result is parsed records only; no file and no path ever reaches the elevated worker.
/// </summary>
internal static class CleanupRestoreService
{
    /// <summary>A backup file name as <see cref="RegistryBackupService"/> builds it: one segment, the known shape, no
    /// control character (a regex end anchor would let a trailing line break through).</summary>
    public static bool IsRegistryBackupName(string? name) =>
        !string.IsNullOrEmpty(name)
        && name.Length <= 120
        && name == Path.GetFileName(name)
        && name.All(c => c >= ' ')
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && RegistryBackupService.BackupMoment(name) is not null;

    /// <summary>The backup file, or null when the name is not a backup name or the file is gone.</summary>
    public static string? RegistryBackupFile(string? backupFolder, string? name)
    {
        if (string.IsNullOrWhiteSpace(backupFolder) || !IsRegistryBackupName(name))
            return null;

        var file = Path.Combine(backupFolder, name!);
        return File.Exists(file) ? file : null;
    }

    /// <summary>True when the driver backup folder of that name still exists in the machine staging root.</summary>
    public static bool DriverBackupExists(string? folderName)
    {
        if (!DriverBackupStaging.IsStagingName(folderName))
            return false;

        try
        {
            return Directory.Exists(DriverBackupStaging.ResolveExistingPath(folderName!));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses the backup and plans the restore; null when the file cannot be read as a registry export.
    /// <paramref name="keyExists"/> is the existence check (the real registry by default), so a key that exists
    /// again today is never part of what is sent.
    /// </summary>
    public static CleanupRestorePlan? PlanRegistry(string backupFile, Func<string, bool>? keyExists = null)
    {
        var parsed = RegistryRestoreParser.ParseFile(backupFile);
        return parsed is null ? null : Plan(parsed.Keys, keyExists ?? RegistryCleanupScanner.KeyExists);
    }

    internal static CleanupRestorePlan Plan(IReadOnlyList<RestoreKeyDto> parsed, Func<string, bool> keyExists)
    {
        var keys = new List<RestoreKeyDto>();
        var present = 0;
        var deferred = 0;
        long bytes = 0;
        foreach (var key in parsed)
        {
            if (keyExists(key.KeyPath))
            {
                present++;
                continue;
            }

            var size = key.Values.Sum(v => (long)v.Data.Length + v.Name.Length * 2 + 16) + key.KeyPath.Length * 2;
            if (keys.Count >= CleanupRestoreRules.MaxKeys || bytes + size > CleanupRestoreRules.MaxTotalDataBytes)
            {
                deferred++;
                continue;
            }

            keys.Add(key);
            bytes += size;
        }

        var entries = keys
            .Where(k => WindowsRegistryRoots.Uninstall.Contains(CleanupRestoreRules.ParentOf(k.KeyPath), StringComparer.OrdinalIgnoreCase))
            .Select(DisplayNameOf)
            .ToList();
        return new CleanupRestorePlan(keys, present, entries, deferred);
    }

    /// <summary>The program's display name when the record has one, else the key's last segment.</summary>
    internal static string DisplayNameOf(RestoreKeyDto key)
    {
        var display = key.Values.FirstOrDefault(v =>
            v.Type == 1 && v.Name.Equals("DisplayName", StringComparison.OrdinalIgnoreCase));
        if (display is not null && display.Data.Length >= 2)
        {
            var text = Encoding.Unicode.GetString(display.Data).TrimEnd('\0').Trim();
            if (text.Length > 0)
                return text.Length > 80 ? text[..80] + "..." : text;
        }

        return key.KeyPath[(key.KeyPath.LastIndexOf('\\') + 1)..];
    }
}
