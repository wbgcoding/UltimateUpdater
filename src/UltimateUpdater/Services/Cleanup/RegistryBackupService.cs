using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The mandatory backup before any registry cleanup write: every root key about to be touched is exported,
/// in memory, into ONE dated file before a single value is deleted. Fails CLOSED, if even one export fails,
/// nothing is deleted this run; a registry writer earns no benefit of the doubt the rest of this app's
/// cleanup does not need.
/// </summary>
public static partial class RegistryBackupService
{
    private const string FilePrefix = "ultimate updater registry backup ";

    /// <summary>The name prefix of the backups the startup, startup-folder and leftover changes write. A series of
    /// its own, so their retention never prunes the backup a registry cleanup just made (and the other way round).
    /// Old backups under <see cref="FilePrefix"/> stay readable for a restore.</summary>
    internal const string ChangeFilePrefix = "ultimate updater registry change backup ";
    private const string RegHeader = "Windows Registry Editor Version 5.00";

    // Win32 registry value type ids (winnt.h REG_*), for reading and writing the RAW type + bytes rather
    // than trust .NET's own widened RegistryValueKind (see AppendValueLine's doc comment).
    private const uint RegSzType = 1;
    private const uint RegExpandSzType = 2;
    private const uint RegBinaryType = 3;
    private const uint RegDwordType = 4;
    private const uint RegMultiSzType = 7;
    private const uint RegLinkType = 6;
    private const uint RegQwordType = 11;

    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorMoreData = 234;
    private const uint RegOptionOpenLink = 0x00000008;
    private const int KeyRead = 0x20019; // STANDARD_RIGHTS_READ | KEY_QUERY_VALUE | KEY_ENUMERATE_SUB_KEYS | KEY_NOTIFY
    private const int KeyReadWrite = 0x2001F; // KEY_READ | KEY_WRITE, the access a writable OpenSubKey asks for
    private const int KeyNameInformationClass = 3; // NtQueryKey's KEY_INFORMATION_CLASS.KeyNameInformation

    // A same-user registry link cycle must never recurse forever; this is generous for any
    // real key tree while still being a hard, provable bound.
    internal const int MaxKeyDepth = 64;

    // A value that keeps growing between the size query and the read retries with the
    // freshly reported size; bounded so a value that never stops growing cannot spin here indefinitely.
    private const int MaxSizeRetries = 5;

    /// <summary>The backup file plus the roots that actually went into it. Only a finding under one of
    /// those roots is covered by the backup: a root that was a link or did not exist at backup time is not,
    /// even if it is an ordinary key again by the time the delete runs. <c>MachineUninstallText</c> is, when asked
    /// for, the same export limited to the machine Uninstall roots: what the elevated cleanup keeps its own
    /// protected copy of (<see cref="RegistryMachineBackup"/>), because a restore of machine keys never trusts the
    /// user-writable backup file.</summary>
    internal sealed record RegistryBackupResult(
        string Path, IReadOnlyList<string> ExportedRoots, string? MachineUninstallText = null);

    /// <summary>The path-only form of <see cref="BackupRootsBeforeWriteAsync"/>.</summary>
    public static async Task<string?> BackupBeforeWriteAsync(
        IReadOnlyList<string> rootKeys, string backupFolder, int retentionCount, LoggingService logging,
        CancellationToken cancellationToken) =>
        (await BackupRootsBeforeWriteAsync(rootKeys, backupFolder, retentionCount, logging, cancellationToken))?.Path;

    /// <summary>
    /// Exports every root key into one backup file under <paramref name="backupFolder"/>, then prunes old
    /// backups of the same series (<paramref name="filePrefix"/>, the registry cleanup's own when null) beyond
    /// <paramref name="retentionCount"/>. Returns the backup file path with the roots it
    /// holds, or null when there was nothing to back up (none of the keys exist) OR when a key that DOES
    /// exist could not be exported, the caller must not delete anything in the latter case, and there is
    /// nothing to delete in the former either way. The folder must lie inside the user profile, or inside
    /// <paramref name="allowedRoot"/> when one is given (the leftover quarantine's own folder).
    /// </summary>
    internal static async Task<RegistryBackupResult?> BackupRootsBeforeWriteAsync(
        IReadOnlyList<string> rootKeys, string backupFolder, int retentionCount, LoggingService logging,
        CancellationToken cancellationToken, string? allowedRoot = null, int maxValueBytes = MaxValueBytes,
        bool valuesOnly = false, bool keepMachineUninstallText = false, string? filePrefix = null)
    {
        if (rootKeys.Count == 0)
            return null;

        // The folder text crosses the pipe from unelevated settings the user can edit freely; without this
        // check an edited (or tampered) settings.json could point an ELEVATED process at an arbitrary path,
        // e.g. a system directory the user could not otherwise write to. Keep the elevated write inside
        // the same boundary the user already fully owns.
        if (!IsWithinUserProfile(backupFolder, allowedRoot))
        {
            logging.Error($"Registry cleanup: refusing to back up to '{backupFolder}', outside the user profile.");
            return null;
        }

        // Checked BEFORE anything is created: creating the folder first would let a junction already
        // sitting in the profile get FOLLOWED by CreateDirectory before this check ever ran. The text check
        // above proves what the path SAYS, not where it LEADS, a junction planted anywhere along it, by
        // the unelevated user who owns the profile outright, sends this elevated write wherever its target
        // points.
        if (CleanupSafety.AncestryLeadsThroughLink(backupFolder))
        {
            logging.Error($"Registry cleanup: refusing to back up to '{backupFolder}', it leads through a link.");
            return null;
        }

        try
        {
            Directory.CreateDirectory(backupFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logging.Error($"Registry cleanup: could not create the backup folder '{backupFolder}'.", ex);
            return null;
        }

        // Re-checked right after creation: CreateDirectory itself resolves through any link planted between
        // the check above and this call, and an attacker could equally have swapped the leaf immediately
        // after it was created. This still cannot close the window across the registry reads below, the
        // final check right before the write does that.
        if (CleanupSafety.AncestryLeadsThroughLink(backupFolder))
        {
            logging.Error($"Registry cleanup: refusing to back up to '{backupFolder}', it leads through a link.");
            return null;
        }

        // Each root's text goes straight into the one merged file text and is dropped, so a big backup is
        // never held as the list of sections AND the merged copy at once.
        var merged = NewMergedText();
        var exportedRoots = new List<string>();
        StringBuilder? machineText = null;
        long exportedChars = 0;

        foreach (var rootKey in rootKeys.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Checked BEFORE exporting: an export that comes back empty must never be read as "the key
            // does not exist", it could just as easily be a key that vanished between this check and the
            // read. Knowing the answer up front lets a real failure fail closed.
            if (!RegistryCleanupScanner.KeyExists(rootKey))
            {
                logging.Info($"Registry cleanup: '{rootKey}' does not exist; nothing to back up there.");
                continue;
            }

            // No temp file: an export written by reg.exe into %TEMP% (a folder the SAME unprivileged user
            // fully owns) would need a handle-plus-owner check to trust back. Reading the key's values
            // directly through the .NET registry API leaves no intermediate file for anyone to swap. Built in the exact same REGEDIT5 shape `reg export` writes, so the merged
            // backup stays a plain, importable .reg file.
            try
            {
                var section = ExportKeyTreeTextOrNull(rootKey, logging, cancellationToken, maxValueBytes: maxValueBytes, valuesOnly: valuesOnly);
                if (section is null)
                {
                    // A link (or a key gone since the check): nothing was read, so nothing under it may be
                    // deleted either.
                    logging.Warn($"Registry cleanup: '{rootKey}' could not be opened without following a link; skipping it and everything under it.");
                    continue;
                }

                // The ceiling is for the whole backup file, not per root: many roots together can add up too.
                exportedChars += section.Length;
                EnsureExportFits(BytesOnDisk(exportedChars), rootKey, MaxExportBytes);

                AppendSection(merged, section);
                if (keepMachineUninstallText && IsMachineUninstallRoot(rootKey))
                    AppendSection(machineText ??= NewMergedText(), section);

                exportedRoots.Add(rootKey);
            }
            // Any exception fails this run closed like every other export error (an OutOfMemoryException or
            // an ArgumentOutOfRangeException out of StringBuilder must not escape). OperationCanceledException
            // is the one deliberate exception: a cancelled run is not a backup failure to log and swallow,
            // it must keep propagating.
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logging.Error($"Registry cleanup: backing up '{rootKey}' failed; nothing will be deleted this run.", ex);
                return null;
            }
        }

        if (exportedRoots.Count == 0)
            return null;

        // Re-checked one last time right before the write that actually lands on disk, closing the window
        // between the first check and this write.
        if (CleanupSafety.AncestryLeadsThroughLink(backupFolder))
        {
            logging.Error($"Registry cleanup: refusing to back up to '{backupFolder}', it leads through a link.");
            return null;
        }

        var encoding = new UnicodeEncoding(false, true);

        // Two categories backed up in the same minute would otherwise build the same date+time name.
        // FileMode.CreateNew refuses to open an existing file at all (never silently overwrites a sibling
        // category's backup), and a collision retries under a counted suffix rather than failing the run.
        var prefix = filePrefix ?? FilePrefix;
        for (var attempt = 1; attempt <= 20; attempt++)
        {
            var backupPath = BuildBackupPath(backupFolder, collisionSuffix: attempt > 1 ? attempt : null, filePrefix: prefix);

            // A name whose protected machine copy still exists (its backup file was pruned) is never reused: a
            // restore of the new backup would otherwise read the old backup's copy.
            if (RegistryMachineBackup.FolderExists(Path.GetFileName(backupPath)))
                continue;

            try
            {
                // Opened with DELETE access so a file that landed in the wrong place is removed through THIS
                // handle, never by re-resolving the path, which a same-user link swap could aim elsewhere.
                using var handle = CleanupNative.CreateFileW(
                    backupPath, GenericWrite | DeleteAccess, 0, IntPtr.Zero, CreateNew, FileAttributeNormal, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error is ErrorFileExists or ErrorAlreadyExists)
                        continue;

                    throw new IOException($"Creating the backup file failed with Win32 error {error}.");
                }

                // The link check above proves what the path SAID a moment ago, not
                // where THIS handle actually landed: a junction planted in the gap between that check and
                // this CreateNew would still have let it succeed, just somewhere else entirely. Verifying
                // the open handle's own resolved path is the only way to know where the bytes about to be
                // written really are, so this is checked before a single byte of the export goes into it.
                if (!WrittenFileLandedInExpectedFolder(handle, backupFolder))
                {
                    logging.Error($"Registry cleanup: the backup file did not land inside '{backupFolder}' as expected; deleting it and refusing to delete anything this run.");
                    SetDeleteOnClose(handle, true);
                    return null;
                }

                // Marked delete-pending before the first byte and cleared only once everything is flushed:
                // a failed or cancelled write (a full disk, say) then removes its own partial file when the
                // handle closes, instead of leaving a truncated .reg that pruning would count as a backup.
                if (!SetDeleteOnClose(handle, true))
                    throw new IOException($"Marking the new backup file for cleanup failed with Win32 error {Marshal.GetLastWin32Error()}.");

                await using var file = new FileStream(handle, FileAccess.Write);
                await using var writer = new StreamWriter(file, encoding);
                foreach (var chunk in merged.GetChunks())
                    await writer.WriteAsync(chunk, cancellationToken);

                await writer.FlushAsync(cancellationToken);

                if (!SetDeleteOnClose(handle, false))
                    throw new IOException($"Keeping the finished backup file failed with Win32 error {Marshal.GetLastWin32Error()}.");

                PruneOldBackups(backupFolder, retentionCount, logging, prefix);
                return new RegistryBackupResult(backupPath, exportedRoots, machineText?.ToString());
            }
            // A real name collision never reaches here, it is answered by CreateNew's own error above. Any
            // IOException at this point is a failed write whose partial file is already gone with the handle,
            // so retrying under the next suffix would only repeat the failure.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logging.Error($"Registry cleanup: could not write the backup file '{backupPath}'.", ex);
                return null;
            }
        }

        logging.Error("Registry cleanup: could not find a free backup filename after 20 attempts.");
        return null;
    }

    /// <summary>
    /// A .reg file's header line must appear exactly once; every export after the first carries its own
    /// copy, which would otherwise corrupt the merged file. Pure and unit-tested on its own.
    /// </summary>
    internal static string MergeSections(IReadOnlyList<string> sections)
    {
        var merged = NewMergedText();
        foreach (var section in sections)
            AppendSection(merged, section);

        return merged.ToString();
    }

    private static StringBuilder NewMergedText() => new StringBuilder(RegHeader).AppendLine().AppendLine();

    /// <summary>True for a machine (HKLM) Uninstall list root: the keys a restore of a removed program entry puts back.</summary>
    internal static bool IsMachineUninstallRoot(string rootKey) =>
        rootKey.StartsWith(@"HKLM\", StringComparison.Ordinal)
        && Platform.WindowsRegistryRoots.Uninstall.Contains(rootKey, StringComparer.OrdinalIgnoreCase);

    private static void AppendSection(StringBuilder merged, string section)
    {
        // Only the section's own LEADING copy of the header is stripped, a value's DATA could
        // legitimately contain this exact text, and a blanket Replace over the whole section would
        // silently destroy that too, corrupting the one artifact a registry cleanup can be undone from.
        var trimmed = section.AsSpan().TrimStart();
        if (trimmed.StartsWith(RegHeader, StringComparison.Ordinal))
            trimmed = trimmed[RegHeader.Length..].TrimStart();

        merged.Append(trimmed).AppendLine();
    }
}
