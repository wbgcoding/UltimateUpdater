using System.IO;
using System.Security.Principal;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// One measured part of Windows' Disk Cleanup: a cleanmgr handler from <c>SafeVolumeCaches</c> that cleans a
/// known folder, shown as its own detail row. The part is only ever READ here (sizes for the scan and for the
/// freed figure); the deleting stays with cleanmgr.
/// </summary>
/// <param name="Handler">The VolumeCaches handler that does the deleting. Must be in <c>SafeVolumeCaches</c>.</param>
/// <param name="NameKey">The resx key of the row's display name.</param>
/// <param name="EntryPath">The path the row carries (display and tooltip only, never deleted from).</param>
/// <param name="Folders">The folders the handler cleans, built from known folders, never from environment variables.</param>
internal sealed record DiskCleanupPart(
    string Handler, string NameKey, CleanupEntryType Type, Func<string> EntryPath, Func<IReadOnlyList<string>> Folders);

public partial class CleanupService
{
    /// <summary>
    /// The parts of the disk-cleanup row that map to a known folder. A handler without a known folder (and one
    /// whose files were not verified, like the setup logs) is simply not here and stays unmeasured.
    /// </summary>
    internal static IReadOnlyList<DiskCleanupPart> DiskCleanupParts { get; } =
    [
        new("Delivery Optimization Files", "CleanupDiskCleanupPartDeliveryOptimization", CleanupEntryType.Cache,
            () => DeliveryOptimizationCache(),
            () => [DeliveryOptimizationCache()]),
        new("Windows Error Reporting Files", "CleanupDiskCleanupPartErrorReports", CleanupEntryType.Other,
            () => WerRoot(),
            () => [Path.Combine(WerRoot(), "ReportArchive"), Path.Combine(WerRoot(), "ReportQueue")]),
    ];

    private static string DeliveryOptimizationCache() => Path.Combine(
        KnownFolderPaths.Windows() ?? string.Empty,
        @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");

    private static string WerRoot() => Path.Combine(
        KnownFolderPaths.ProgramData() ?? string.Empty, @"Microsoft\Windows\WER");

    /// <summary>Test seam: which cleanmgr handlers exist on this Windows build. Null = ask the registry.</summary>
    internal Func<string, bool>? DiskCleanupHandlerPresent { get; init; }

    /// <summary>Test seam: the folders of a part. Null = the known folders.</summary>
    internal Func<DiskCleanupPart, IReadOnlyList<string>>? DiskCleanupFolders { get; init; }

    /// <summary>Test seam: whether a folder can be listed by this account. Null = try it.</summary>
    internal Func<string, bool>? DiskCleanupFolderListable { get; init; }

    private bool HandlerExists(string handler)
    {
        if (DiskCleanupHandlerPresent is { } seam)
            return seam(handler);

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\" + handler);
            return key is not null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the size of every part whose handler is allow-listed AND present on this machine, so the row only
    /// ever promises what the unattended profile will really run. Read-only; a folder behind a link, outside a
    /// local drive or unreadable is left out rather than guessed at.
    /// </summary>
    internal IReadOnlyList<CleanupEntry> MeasureDiskCleanupParts(CancellationToken cancellationToken)
    {
        var entries = new List<CleanupEntry>();
        foreach (var part in DiskCleanupParts)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!SafeVolumeCaches.Contains(part.Handler, StringComparer.OrdinalIgnoreCase) || !HandlerExists(part.Handler))
                continue;

            long bytes = 0;
            var files = 0;
            var oldest = DateTimeOffset.MaxValue;
            var newest = DateTimeOffset.MinValue;
            var folderRead = false;
            var folderUnreadable = false;
            foreach (var folder in DiskCleanupFolders?.Invoke(part) ?? part.Folders())
            {
                if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder) || !CleanupSafety.IsLocalPathWithoutLinks(folder))
                    continue;

                // The listing below skips what it cannot open, so an unlistable folder would read as an empty one
                // (a measured 0 B). Only a folder this account can really list counts as read, and a part with one
                // it cannot list stays unmeasured: a figure for the rest would understate what Windows then cleans.
                if (!(DiskCleanupFolderListable ?? CanListFolder)(folder))
                {
                    folderUnreadable = true;
                    continue;
                }

                folderRead = true;
                foreach (var file in EnumerateFileDetails(folder, [], cancellationToken, measureAllocation: true))
                {
                    bytes += file.Length;
                    files++;
                    var written = new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero);
                    if (written < oldest)
                        oldest = written;
                    if (written > newest)
                        newest = written;
                }
            }

            // A folder that was read and is empty IS a measurement (0 B): the row then counts as measured and
            // says "nothing found". A part without any readable folder, or with one it could not read, stays unmeasured.
            if (!folderRead || folderUnreadable)
                continue;

            if (files == 0)
                oldest = newest = DateTimeOffset.MinValue;

            entries.Add(new CleanupEntry(
                part.EntryPath(), LocalizationService.Instance[part.NameKey], bytes, files, oldest, newest, part.Type));
        }

        return entries;
    }

    /// <summary>True when the folder can be listed (empty or not); a denied or failing listing is "not read".</summary>
    private static bool CanListFolder(string folder)
    {
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// The outcome of a finished Disk Cleanup run: the measured parts again, and per part what it lost, never
    /// below zero (a part that grew while cleanmgr ran frees nothing, it does not subtract from the others).
    /// Nothing measured before means nothing to report, as before.
    /// </summary>
    internal CleanupOutcome FreedByParts(
        IReadOnlyList<CleanupEntry> before, CancellationToken cancellationToken,
        Func<CancellationToken, IReadOnlyList<CleanupEntry>>? measure = null)
    {
        if (before.Count == 0)
            return new CleanupOutcome(0, 0, 0);

        IReadOnlyList<CleanupEntry> after;
        try
        {
            after = (measure ?? MeasureDiskCleanupParts)(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new CleanupOutcome(0, 0, 0, WasStopped: true);
        }

        long freed = 0;
        var files = 0;
        foreach (var part in before)
        {
            var left = after.FirstOrDefault(e => string.Equals(e.Path, part.Path, StringComparison.OrdinalIgnoreCase));
            freed += Math.Max(0, part.Bytes - (left?.Bytes ?? 0));
            files += Math.Max(0, part.Files - (left?.Files ?? 0));
        }

        return new CleanupOutcome(freed, files, 0);
    }

    private CleanupScanResult ScanDiskCleanupParts(CancellationToken cancellationToken)
    {
        var entries = MeasureDiskCleanupParts(cancellationToken);
        return new CleanupScanResult(entries.Sum(e => e.Bytes), entries.Sum(e => e.Files), 0) { Entries = entries };
    }

    // ---- Windows.old: measured here, removed only by Windows' own previous-installations handler ----

    /// <summary>The folders a feature update leaves on the system drive, in the order they are listed.</summary>
    private static readonly string[] PreviousInstallationFolderNames = ["Windows.old", "$Windows.~BT", "$Windows.~WS"];

    /// <summary>Test seam: the folders measured as the previous installation. Null = the system drive's own.</summary>
    internal Func<IReadOnlyList<string>>? WindowsOldFolders { get; init; }

    /// <summary>Test seam: the owner a previous-installation folder counts as having, instead of the one on disk.</summary>
    internal Func<string, SecurityIdentifier?>? PreviousInstallationOwner { get; init; }

    /// <summary>True for a real folder, no link on the way, that an installer account (Administrators, SYSTEM,
    /// TrustedInstaller) owns. A standard user can create <c>C:\Windows.old</c> or <c>C:\$Windows.~BT</c>
    /// themselves; one such planted folder must neither be measured nor handed to the elevated cleanmgr run.</summary>
    private bool IsTrustedPreviousInstallation(string folder) =>
        Path.IsPathFullyQualified(folder) && Directory.Exists(folder) && CleanupSafety.IsLocalPathWithoutLinks(folder)
        && CleanupSafety.IsOwnedByInstaller(folder, PreviousInstallationOwner);

    /// <summary>The previous-installation folder that exists but is not trusted (another owner, a link, not a
    /// folder), or null. A run of the previous-installations profile is refused while there is one.</summary>
    private string? FirstUntrustedPreviousInstallation() =>
        (WindowsOldFolders?.Invoke() ?? SystemDrivePreviousInstallationFolders())
            .FirstOrDefault(folder => (Directory.Exists(folder) || File.Exists(folder)) && !IsTrustedPreviousInstallation(folder));

    /// <summary>Upper bound for one folder's walk: far above a real Windows.old, so the figure stays a total and a
    /// walk that never ends (a tree that keeps growing) still stops.</summary>
    private const int WindowsOldMaxFiles = 5_000_000;

    private static IReadOnlyList<string> SystemDrivePreviousInstallationFolders()
    {
        // The system drive is read from the Windows folder, never from %SystemDrive% (a variable the caller controls).
        var root = Path.GetPathRoot(KnownFolderPaths.Windows());
        return string.IsNullOrEmpty(root)
            ? []
            : PreviousInstallationFolderNames.Select(name => Path.Combine(root, name)).ToList();
    }

    /// <summary>
    /// Reads the size of Windows.old and of the upgrade folders that exist. Read only: nothing is opened for
    /// writing and a folder that is itself a link is never entered. A missing folder gives no entry, so a machine
    /// without a previous installation shows nothing to clean.
    /// </summary>
    internal IReadOnlyList<CleanupEntry> MeasureWindowsOld(CancellationToken cancellationToken)
    {
        var entries = new List<CleanupEntry>();
        foreach (var folder in WindowsOldFolders?.Invoke() ?? SystemDrivePreviousInstallationFolders())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsTrustedPreviousInstallation(folder))
                continue;

            var bytes = DirectorySizeWalker.Measure(
                folder, DirectorySizeWalker.DefaultMaxDepth, WindowsOldMaxFiles, cancellationToken);
            if (bytes <= 0)
                continue;

            var written = DateTimeOffset.MinValue;
            try
            {
                written = new DateTimeOffset(Directory.GetLastWriteTimeUtc(folder), TimeSpan.Zero);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
            {
                // the date is only shown; a folder that will not tell it keeps the minimum
            }

            entries.Add(new CleanupEntry(
                folder, Path.GetFileName(folder), bytes, 0, written, written, CleanupEntryType.Other));
        }

        return entries;
    }

    private CleanupScanResult ScanWindowsOld(CancellationToken cancellationToken)
    {
        var entries = MeasureWindowsOld(cancellationToken);
        return new CleanupScanResult(entries.Sum(e => e.Bytes), 0, 0) { Entries = entries };
    }
}
