using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>One system restore point as Windows lists it.</summary>
public sealed record RestorePointInfo(int SequenceNumber, DateTimeOffset CreatedAt, string Description)
{
    /// <summary>The creation time a store reports when Windows gave none or an unreadable one.</summary>
    public static readonly DateTimeOffset UnreadableTime = DateTimeOffset.MinValue;

    /// <summary>True when the creation time could not be read.</summary>
    public bool HasUnreadableTime => CreatedAt == UnreadableTime;
}

/// <summary>Where the trimmer reads and removes restore points. The real one talks to Windows; tests stand in a fake.</summary>
internal interface IRestorePointStore
{
    /// <summary>Every restore point, in no particular order. Throws when the list cannot be read.</summary>
    IReadOnlyList<RestorePointInfo> List();

    /// <summary>Removes one restore point by its sequence number. True when Windows reports success.</summary>
    bool Remove(int sequenceNumber);

    /// <summary>The space the system volume's shadow copies use, in bytes; null when it cannot be read. This is every
    /// shadow copy of the volume (backup tools, Previous Versions), not only the restore points.</summary>
    long? UsedBytes();

    /// <summary>How many shadow copies the system volume holds, whoever made them; null when it cannot be read.</summary>
    int? ShadowCopyCount();
}

/// <summary>
/// Keeps only the newest system restore point. Runs in the elevated worker, and nowhere else. A restore point is removed
/// only by its own sequence number through the restore API; the volume's other shadow copies (backups, previous versions)
/// are never listed, never touched.
/// </summary>
internal sealed class RestorePointTrimmer(IRestorePointStore store, LoggingService logging)
{
    /// <summary>The restore points that would go: every one except the newest, oldest first. Empty with fewer than two.
    /// The newest is the highest sequence number: Windows hands them out in creation order, while a creation time moves
    /// with the clock (a clock set back would make an old point look new).</summary>
    internal static IReadOnlyList<RestorePointInfo> Superseded(IReadOnlyList<RestorePointInfo> all) =>
        [.. all
            .OrderByDescending(p => p.SequenceNumber)
            .Skip(1)
            .OrderBy(p => p.SequenceNumber)];

    /// <summary>A list with a point whose creation time cannot be read is not trusted: nothing is removed from it.</summary>
    private static bool HasUnreadableTime(IReadOnlyList<RestorePointInfo> all) => all.Any(p => p.HasUnreadableTime);

    /// <summary>How many restore points would go and about how much space they use. The figure is the volume's used space
    /// shared out by count, so it is an estimate and is shown as "about". The used space belongs to every shadow copy of
    /// the volume: when the volume holds other copies than the restore points (or the count cannot be read) the share
    /// would be a guess many times too high, so the size is reported as unknown (<c>SizeUnknown</c>, bytes 0).</summary>
    internal (int Count, long Bytes, bool SizeUnknown) Measure()
    {
        try
        {
            var all = store.List();
            if (HasUnreadableTime(all))
                return (0, 0, false);

            var superseded = Superseded(all);
            if (superseded.Count == 0)
                return (0, 0, false);

            var used = store.UsedBytes();
            if (used is null || store.ShadowCopyCount() != all.Count)
                return (superseded.Count, 0, true);

            return (superseded.Count, used.Value * superseded.Count / all.Count, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logging.Info($"Cleanup: the restore points could not be listed: {ex.Message}");
            return (0, 0, false);
        }
    }

    /// <summary>Removes every restore point but the newest. Freed is the used space before minus after, so a point Windows
    /// would not let go is not credited; a point that was refused counts as skipped.</summary>
    internal CleanupOutcome Trim(IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
    {
        IReadOnlyList<RestorePointInfo> superseded;
        try
        {
            var all = store.List();
            if (HasUnreadableTime(all))
            {
                logging.Warn("Cleanup: a restore point has no readable creation time, so none were removed.");
                return CleanupOutcome.Failure();
            }

            superseded = Superseded(all);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logging.Warn($"Cleanup: the restore points could not be listed: {ex.Message}");
            return CleanupOutcome.Failure();
        }

        if (superseded.Count == 0)
            return new CleanupOutcome(0, 0, 0);

        long? before = null;
        var removed = 0;
        var refused = 0;
        try
        {
            before = store.UsedBytes();
            foreach (var point in superseded)
            {
                if (cancellationToken.IsCancellationRequested)
                    return Finish(before, removed, refused, stopped: true);

                progress?.Report(new CleanupProgress(point.Description, (removed + refused) * 100d / superseded.Count, 0));
                if (store.Remove(point.SequenceNumber))
                {
                    removed++;
                }
                else
                {
                    refused++;
                    logging.Info($"Cleanup: restore point {point.SequenceNumber} was not removed.");
                }
            }

            return Finish(before, removed, refused, stopped: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logging.Warn($"Cleanup: removing the restore points stopped on an error: {ex.Message}");
            return removed == 0 ? CleanupOutcome.Failure() : new CleanupOutcome(0, removed, refused + 1);
        }
    }

    private CleanupOutcome Finish(long? before, int removed, int refused, bool stopped)
    {
        var after = store.UsedBytes();
        var freed = before is { } b && after is { } a ? Math.Max(0, b - a) : 0;
        return new CleanupOutcome(freed, removed, refused, WasStopped: stopped);
    }
}

/// <summary>The restore points of this machine: listed through WMI, removed through the restore API.</summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsRestorePointStore : IRestorePointStore
{
    // SRRemoveRestorePoint comes from the system's own library: the app's import resolver maps the name to System32.
    [DllImport("srclient.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SRRemoveRestorePoint(int sequenceNumber);

    [GeneratedRegex(@"Volume\{(?<g>[0-9A-Fa-f\-]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex VolumeGuid();

    public IReadOnlyList<RestorePointInfo> List()
    {
        var result = new List<RestorePointInfo>();
        using var searcher = new ManagementObjectSearcher(
            @"\\.\root\default", "SELECT SequenceNumber, CreationTime, Description FROM SystemRestore");
        foreach (var item in searcher.Get().Cast<ManagementBaseObject>())
        {
            using (item)
            {
                result.Add(new RestorePointInfo(
                    Convert.ToInt32(item["SequenceNumber"], System.Globalization.CultureInfo.InvariantCulture),
                    ParseTime(item["CreationTime"] as string),
                    item["Description"] as string ?? string.Empty));
            }
        }

        return result;
    }

    /// <summary>The creation time of a restore point, or <see cref="RestorePointInfo.UnreadableTime"/> when Windows gave none
    /// or one that does not parse.</summary>
    internal static DateTimeOffset ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return RestorePointInfo.UnreadableTime;

        try
        {
            var created = ManagementDateTimeConverter.ToDateTime(text);
            return created == DateTime.MinValue ? RestorePointInfo.UnreadableTime : new DateTimeOffset(created);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            return RestorePointInfo.UnreadableTime;
        }
    }

    public bool Remove(int sequenceNumber) => SRRemoveRestorePoint(sequenceNumber) == 0;

    /// <summary>The volume GUID of the system drive; null when it cannot be found.</summary>
    private static string? SystemVolumeGuid()
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
        if (string.IsNullOrEmpty(systemRoot))
            return null;

        string? deviceGuid = null;
        using (var volumes = new ManagementObjectSearcher(
                   @"\\.\root\cimv2", $"SELECT DeviceID FROM Win32_Volume WHERE DriveLetter = '{systemRoot}'"))
        {
            foreach (var volume in volumes.Get().Cast<ManagementBaseObject>())
            {
                using (volume)
                    deviceGuid = VolumeGuid().Match(volume["DeviceID"] as string ?? string.Empty).Groups["g"].Value;
            }
        }

        return string.IsNullOrEmpty(deviceGuid) ? null : deviceGuid;
    }

    public int? ShadowCopyCount()
    {
        try
        {
            if (SystemVolumeGuid() is not { } deviceGuid)
                return null;

            var count = 0;
            using var copies = new ManagementObjectSearcher(@"\\.\root\cimv2", "SELECT VolumeName FROM Win32_ShadowCopy");
            foreach (var row in copies.Get().Cast<ManagementBaseObject>())
            {
                using (row)
                {
                    var match = VolumeGuid().Match(row["VolumeName"] as string ?? string.Empty);
                    if (match.Success && string.Equals(match.Groups["g"].Value, deviceGuid, StringComparison.OrdinalIgnoreCase))
                        count++;
                }
            }

            return count;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException
                                       or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public long? UsedBytes()
    {
        try
        {
            if (SystemVolumeGuid() is not { } deviceGuid)
                return null;

            long used = 0;
            var found = false;
            using var storage = new ManagementObjectSearcher(@"\\.\root\cimv2", "SELECT Volume, UsedSpace FROM Win32_ShadowStorage");
            foreach (var row in storage.Get().Cast<ManagementBaseObject>())
            {
                using (row)
                {
                    var match = VolumeGuid().Match(row["Volume"] as string ?? string.Empty);
                    if (!match.Success || !string.Equals(match.Groups["g"].Value, deviceGuid, StringComparison.OrdinalIgnoreCase))
                        continue;

                    used += Convert.ToInt64(row["UsedSpace"], System.Globalization.CultureInfo.InvariantCulture);
                    found = true;
                }
            }

            return found ? used : null;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException
                                       or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
