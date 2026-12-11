using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// What the drive really gained: free space per affected drive right before the run, compared with the same
// drives read again when it ended (the refresh before the finished state shows).
public partial class CleanupViewModel
{
    /// <summary>A difference below this is the disk's own noise (other programs writing), never worth an explanation.</summary>
    private const long RealGainNoiseBytes = 1024 * 1024;

    /// <summary>Free bytes per drive root ("C:\") taken right before the run started.</summary>
    private IReadOnlyDictionary<string, long> _freeBeforeRun = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads the free space of every affected drive; called once per run, after the restore-point decision.</summary>
    internal void RecordFreeBeforeRun()
    {
        var before = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in AffectedRootsNow())
        {
            if (FreeBytesReader(root) is { } free)
                before[root] = free;
        }

        _freeBeforeRun = before;
        OnPropertyChanged(nameof(RealGainLines));
    }

    /// <summary>The free bytes the run started from on the system drive, or null when it could not be read.</summary>
    private long? SystemFreeBefore => _freeBeforeRun.TryGetValue(SystemRootNormalized, out var free) ? free : null;

    /// <summary>The free bytes the system drive has now, as the last refresh read them.</summary>
    private long? SystemFreeAfter => SystemDriveFree?.FreeBytes;

    /// <summary>The drives with a figure from before AND after the run, with the change.</summary>
    private IEnumerable<(CleanupDriveFreeViewModel Drive, long Gain)> DriveGains() =>
        DriveFree.Where(d => _freeBeforeRun.ContainsKey(d.Root))
            .Select(d => (d, d.FreeBytes - _freeBeforeRun[d.Root]));

    /// <summary>"C: now has 120 GB free (+1.2 GB)", one line per drive the run could have changed (at most four).</summary>
    public IReadOnlyList<string> RealGainLines => !IsFinished
        ? []
        : DriveGains().Take(MaxDriveLines).Select(g => g.Gain > 0
            ? string.Format(Loc["CleanupRealGain"], g.Drive.Caption, ByteSize.Format(g.Drive.FreeBytes), ByteSize.Format(g.Gain))
            : string.Format(Loc["CleanupRealGainNegative"], g.Drive.Caption, ByteSize.Format(g.Drive.FreeBytes))).ToList();

    public bool HasRealGain => RealGainLines.Count > 0;

    /// <summary>True when what the drives gained and what the run reports as freed are further apart than ten percent of the freed figure (and more than the disk's noise).</summary>
    internal static bool RealGainDiffers(long freedBytes, long gainedBytes)
    {
        var difference = Math.Abs(gainedBytes - freedBytes);
        return difference > RealGainNoiseBytes && difference > freedBytes / 10.0;
    }

    public bool ShowsRealGainExplanation => HasRealGain && RealGainDiffers(FreedBytes, DriveGains().Sum(g => g.Gain));

    public string RealGainExplainText => Loc["CleanupRealGainExplain"];

    private void RaiseRealGain()
    {
        OnPropertyChanged(nameof(RealGainLines));
        OnPropertyChanged(nameof(HasRealGain));
        OnPropertyChanged(nameof(ShowsRealGainExplanation));
        OnPropertyChanged(nameof(RealGainExplainText));
    }
}
