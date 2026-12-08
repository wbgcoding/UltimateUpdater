using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>One system restore point as Windows lists it.</summary>
public sealed record RestorePointInfo(int SequenceNumber, DateTimeOffset CreatedAt, string Description);

/// <summary>Where the trimmer reads and removes restore points. The real one talks to Windows; tests stand in a fake.</summary>
internal interface IRestorePointStore
{
    /// <summary>Every restore point, in no particular order. Throws when the list cannot be read.</summary>
    IReadOnlyList<RestorePointInfo> List();

    /// <summary>Removes one restore point by its sequence number. True when Windows reports success.</summary>
    bool Remove(int sequenceNumber);

    /// <summary>The space the system volume's restore points use, in bytes; null when it cannot be read.</summary>
    long? UsedBytes();
}

/// <summary>
/// Keeps only the newest system restore point. Runs in the elevated worker, and nowhere else. A restore point is removed
/// only by its own sequence number through the restore API; the volume's other shadow copies (backups, previous versions)
/// are never listed, never touched.
/// </summary>
internal sealed class RestorePointTrimmer(IRestorePointStore store, LoggingService logging)
{
    /// <summary>The restore points that would go: every one except the newest, oldest first. Empty with fewer than two.</summary>
    internal static IReadOnlyList<RestorePointInfo> Superseded(IReadOnlyList<RestorePointInfo> all) =>
        [.. all
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.SequenceNumber)
            .Skip(1)
            .OrderBy(p => p.CreatedAt)
            .ThenBy(p => p.SequenceNumber)];

    /// <summary>How many restore points would go and about how much space they use. The figure is the volume's used space
    /// shared out by count, so it is an estimate and is shown as "about".</summary>
    internal (int Count, long Bytes) Measure()
    {
        try
        {
            var all = store.List();
            var superseded = Superseded(all);
            if (superseded.Count == 0)
                return (0, 0);

            var used = store.UsedBytes() ?? 0;
            return (superseded.Count, used * superseded.Count / all.Count);
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException
                                       or InvalidOperationException)
        {
            logging.Info($"Cleanup: the restore points could not be listed: {ex.Message}");
            return (0, 0);
        }
    }

    /// <summary>Removes every restore point but the newest. Freed is the used space before minus after, so a point Windows
    /// would not let go is not credited; a point that was refused counts as skipped.</summary>
    internal CleanupOutcome Trim(IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
    {
        IReadOnlyList<RestorePointInfo> superseded;
        try
        {
            superseded = Superseded(store.List());
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException
                                       or InvalidOperationException)
        {
            logging.Warn($"Cleanup: the restore points could not be listed: {ex.Message}");
            return CleanupOutcome.Failure();
        }

        if (superseded.Count == 0)
            return new CleanupOutcome(0, 0, 0);

        var before = store.UsedBytes();
        var removed = 0;
        var refused = 0;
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
                var created = item["CreationTime"] is string text
                    ? ManagementDateTimeConverter.ToDateTime(text)
                    : DateTime.MinValue;
                result.Add(new RestorePointInfo(
                    Convert.ToInt32(item["SequenceNumber"], System.Globalization.CultureInfo.InvariantCulture),
                    new DateTimeOffset(created),
                    item["Description"] as string ?? string.Empty));
            }
        }

        return result;
    }

    public bool Remove(int sequenceNumber) => SRRemoveRestorePoint(sequenceNumber) == 0;

    public long? UsedBytes()
    {
        try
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

            if (string.IsNullOrEmpty(deviceGuid))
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
