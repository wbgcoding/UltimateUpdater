using System.IO;
using System.Text;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>What a registry restore would do today: the records to send, how many already exist again, and the
/// entry names the confirmation lists.</summary>
internal sealed record CleanupRestorePlan(
    IReadOnlyList<RestoreKeyDto> Keys, int AlreadyPresent, IReadOnlyList<string> Entries, int Deferred, int MachineUnavailable = 0)
{
    /// <summary>The same program entries with what the confirmation shows: machine or user hive and the uninstall
    /// command the entry carries (so a restored machine entry is never a surprise about what it can run later).</summary>
    public IReadOnlyList<CleanupRestoreEntry> Details { get; init; } = [];

    /// <summary>How many of the restored program entries live in the machine hive.</summary>
    public int MachineEntryCount => Details.Count(d => d.Machine);

    /// <summary>What the confirmation counts: the program entries, or every key when none is a program entry.</summary>
    public int EntryCount => Entries.Count > 0 ? Entries.Count : Keys.Count;
}

/// <summary>One program entry of a restore plan as the confirmation shows it.</summary>
internal sealed record CleanupRestoreEntry(string Name, bool Machine, string? UninstallCommand);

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

    /// <summary>The backup file, or null when the name is not a backup name, the file is gone, the folder lies outside
    /// the user profile or the way to the file leads through a link: the same two checks the writer applies before it
    /// writes there (<c>userProfile</c> only for tests).</summary>
    public static string? RegistryBackupFile(string? backupFolder, string? name, string? userProfile = null)
    {
        if (string.IsNullOrWhiteSpace(backupFolder) || !IsRegistryBackupName(name)
            || !RegistryBackupService.IsWithinUserProfile(backupFolder, userProfile))
            return null;

        var file = Path.Combine(backupFolder, name!);
        return File.Exists(file) && !CleanupSafety.AncestryLeadsThroughLink(file) ? file : null;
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
    /// again today is never part of what is sent. The user's own hive (HKCU) comes from the backup file; the machine
    /// keys (HKLM) never do: that file is writable by the signed-in user, so they come from the protected copy the
    /// elevated cleanup kept (<paramref name="machineCopy"/>, by default <see cref="RegistryMachineBackup.ReadForDisplay"/>).
    /// A machine key only the user's file holds (an older backup, or a planted one) is counted as unavailable.
    /// </summary>
    public static CleanupRestorePlan? PlanRegistry(
        string backupFile, Func<string, bool>? keyExists = null,
        Func<string, RegistryMachineBackup.ReadResult>? machineCopy = null)
    {
        var parsed = RegistryRestoreParser.ParseFile(backupFile);
        if (parsed is null)
            return null;

        var exists = keyExists ?? RegistryCleanupScanner.KeyExists;
        var copy = (machineCopy ?? RegistryMachineBackup.ReadForDisplay)(Path.GetFileName(backupFile));
        var user = parsed.Keys.Where(k => k.KeyPath.StartsWith(@"HKCU\", StringComparison.Ordinal));
        IReadOnlyList<RestoreKeyDto> machine = copy.Status == RegistryMachineBackup.ReadStatus.Ok ? copy.Keys : [];
        var plan = Plan([.. user, .. machine], exists);

        var held = new HashSet<string>(machine.Select(k => k.KeyPath), StringComparer.OrdinalIgnoreCase);
        var unavailable = parsed.Keys.Count(k =>
            k.KeyPath.StartsWith(@"HKLM\", StringComparison.Ordinal)
            && CleanupRestoreRules.KeyPathRefusal(k.KeyPath) is null
            && !held.Contains(k.KeyPath)
            && !exists(k.KeyPath));
        return plan with { MachineUnavailable = unavailable };
    }

    internal static CleanupRestorePlan Plan(IReadOnlyList<RestoreKeyDto> parsed, Func<string, bool> keyExists)
    {
        var keys = new List<RestoreKeyDto>();
        var present = 0;
        var deferred = 0;
        long bytes = 0;
        // The entries (directly below an Uninstall root) go first: a deeper key is only taken along with an entry that
        // is part of this plan, never created inside a program entry that exists today.
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in parsed.OrderBy(k => CleanupRestoreRules.DepthOf(k.KeyPath)))
        {
            if (keyExists(key.KeyPath))
            {
                present++;
                continue;
            }

            var entry = CleanupRestoreRules.EntryOf(key.KeyPath);
            if (entry is not null && !entry.Equals(key.KeyPath, StringComparison.OrdinalIgnoreCase) && !planned.Contains(entry))
                continue;

            var size = key.Values.Sum(v => (long)v.Data.Length + v.Name.Length * 2 + 16) + key.KeyPath.Length * 2;
            if (keys.Count >= CleanupRestoreRules.MaxKeys || bytes + size > CleanupRestoreRules.MaxTotalDataBytes)
            {
                deferred++;
                continue;
            }

            keys.Add(key);
            planned.Add(key.KeyPath);
            bytes += size;
        }

        var programs = keys
            .Where(k => WindowsRegistryRoots.Uninstall.Contains(CleanupRestoreRules.ParentOf(k.KeyPath), StringComparer.OrdinalIgnoreCase))
            .ToList();
        var details = programs
            .Select(k => new CleanupRestoreEntry(
                DisplayNameOf(k), k.KeyPath.StartsWith(@"HKLM\", StringComparison.Ordinal), UninstallCommandOf(k)))
            .ToList();
        return new CleanupRestorePlan(keys, present, details.Select(d => d.Name).ToList(), deferred) { Details = details };
    }

    /// <summary>The command the entry would run to uninstall (quiet form first), single line and capped, or null.</summary>
    internal static string? UninstallCommandOf(RestoreKeyDto key)
    {
        foreach (var name in new[] { "QuietUninstallString", "UninstallString" })
        {
            var value = key.Values.FirstOrDefault(v =>
                (v.Type == 1 || v.Type == 2) && v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (value is null || value.Data.Length < 2)
                continue;

            var text = new string(Encoding.Unicode.GetString(value.Data).TrimEnd('\0')
                .Select(c => c < ' ' ? ' ' : c).ToArray()).Trim();
            if (text.Length > 0)
                return text.Length > 160 ? text[..160] + "..." : text;
        }

        return null;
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
