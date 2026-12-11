using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// How long the ticked areas take: the figure in the header and the "last time" hint on each row.
public partial class CleanupViewModel
{
    private CleanupDurationEstimator? _durationEstimator;

    /// <summary>Built from the history rows (newest first) and dropped whenever they change.</summary>
    internal CleanupDurationEstimator DurationEstimator =>
        _durationEstimator ??= new CleanupDurationEstimator(History.Select(row => row.Entry));

    /// <summary>
    /// The slowest lane of the given rows (lanes run side by side, the steps of one lane add up). When ResetBase is
    /// part of the run the plain component cleanup is not run at all, so it is not counted either.
    /// </summary>
    internal TimeSpan EstimateDuration(IEnumerable<CleanupItemViewModel> rows)
    {
        var targets = rows.Select(i => i.Target).ToList();
        if (targets.Any(t => t.Id == "component-resetbase"))
            targets.RemoveAll(t => t.Id == "component-cleanup");

        return DurationEstimator.Estimate(targets, t => LaneFor(t.Kind));
    }

    /// <summary>What the ticked areas would take; <see cref="TimeSpan.Zero"/> with nothing ticked.</summary>
    public TimeSpan EstimatedDuration => EstimateDuration(Items.Where(CountsAsSelected));

    public bool ShowsEstimatedDuration => IsChoosing && Items.Any(CountsAsSelected);

    /// <summary>"About 12 min": at least one minute, so a quick selection never reads "About under a minute".</summary>
    public string EstimatedDurationText => string.Format(
        Loc["CleanupEstimatedDuration"], CleanupDurationText.Format(EstimatedDuration, floorAtMinute: true));

    /// <summary>The history changed (a run was added or removed): the recorded medians are stale.</summary>
    private void InvalidateDurations()
    {
        _durationEstimator = null;
        RaiseDurations();
    }

    private void RaiseDurations()
    {
        var estimator = DurationEstimator;
        foreach (var item in Items)
            item.LastRunTook = estimator.Recorded(item.Target.Id);

        OnPropertyChanged(nameof(EstimatedDuration));
        OnPropertyChanged(nameof(ShowsEstimatedDuration));
        OnPropertyChanged(nameof(EstimatedDurationText));
    }
}
