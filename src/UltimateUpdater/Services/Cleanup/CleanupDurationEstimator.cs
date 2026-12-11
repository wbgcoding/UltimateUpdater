namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// How long an area takes, for the figure above the selection and the "last time" hint on each row. The basis
/// is what this PC recorded: the median of the last <see cref="Window"/> finished runs of the same area (a
/// median, so one run that fought a busy disk does not skew it). An area never run has a rough built-in guess
/// by kind. The estimate of a selection is the slowest lane, because the lanes run side by side and the steps
/// inside a lane are summed.
/// </summary>
public sealed class CleanupDurationEstimator
{
    /// <summary>How many of an area's latest recorded durations the median is taken over.</summary>
    internal const int Window = 5;

    private readonly Dictionary<string, TimeSpan> _recorded;

    /// <param name="history">Earlier runs, newest first (the order <see cref="CleanupHistoryService.Load"/> returns).</param>
    public CleanupDurationEstimator(IEnumerable<CleanupHistoryEntry> history)
    {
        var samples = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        foreach (var area in history.SelectMany(e => e.Areas))
        {
            // Only a finished area says how long it takes; a skipped or stopped one ended early.
            if (area.NotDone || area.DurationMs is not > 0)
                continue;

            if (!samples.TryGetValue(area.Id, out var list))
                samples[area.Id] = list = [];

            if (list.Count < Window)
                list.Add(area.DurationMs.Value);
        }

        _recorded = samples.ToDictionary(p => p.Key, p => Median(p.Value));
    }

    /// <summary>What this PC took for the area before; null when it never finished it.</summary>
    public TimeSpan? Recorded(string targetId) => _recorded.TryGetValue(targetId, out var span) ? span : null;

    /// <summary>The recorded median, else the built-in guess for the kind.</summary>
    public TimeSpan Estimate(CleanupTarget target) => Recorded(target.Id) ?? Guess(target);

    /// <summary>The slowest lane of the selection. <paramref name="laneOf"/> names the lane of a target; the rows of one lane add up.</summary>
    public TimeSpan Estimate<TLane>(IEnumerable<CleanupTarget> targets, Func<CleanupTarget, TLane> laneOf)
        where TLane : notnull =>
        targets.GroupBy(laneOf)
            .Select(lane => lane.Aggregate(TimeSpan.Zero, (sum, target) => sum + Estimate(target)))
            .DefaultIfEmpty(TimeSpan.Zero)
            .Max();

    /// <summary>The built-in guess for an area with no record.</summary>
    internal static TimeSpan Guess(CleanupTarget target) => target.Kind switch
    {
        CleanupKind.Directories => TimeSpan.FromSeconds(10),
        CleanupKind.RecycleBin => TimeSpan.FromSeconds(5),
        CleanupKind.DiskCleanup => TimeSpan.FromMinutes(3),
        CleanupKind.SystemRepair => target.Id switch
        {
            "system-repair-dism" => TimeSpan.FromMinutes(20),
            "system-repair-sfc" => TimeSpan.FromMinutes(15),
            "component-cleanup" => TimeSpan.FromMinutes(10),
            "component-resetbase" => TimeSpan.FromMinutes(15),
            _ => TimeSpan.FromMinutes(10),
        },
        CleanupKind.Defragmentation => target.MediaType == DriveMediaType.Hdd
            ? TimeSpan.FromMinutes(60)
            : TimeSpan.FromMinutes(1),
        _ => TimeSpan.FromSeconds(30),
    };

    private static TimeSpan Median(List<long> millis)
    {
        var sorted = millis.OrderBy(m => m).ToList();
        var middle = sorted.Count / 2;
        var ms = sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return TimeSpan.FromMilliseconds(ms);
    }
}
