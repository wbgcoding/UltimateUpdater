namespace UltimateUpdater.ViewModels.Cleanup;

// A temp or cache row's "only files older than" age: saved, then that row alone is measured again.
public partial class CleanupViewModel
{
    /// <summary>Rows whose age changed while a scan or run owned the list; re-measured once it is free again.</summary>
    private readonly HashSet<CleanupItemViewModel> _minAgeRescanPending = [];

    private void OnMinFileAgeChanged(CleanupItemViewModel item, int hours)
    {
        _settings.Current.CleanupMinFileAgeHours[item.Target.Id] = hours;
        _settings.SaveDeferred();

        _minAgeRescanPending.Add(item);
        RunPendingMinAgeRescans();
    }

    /// <summary>Re-measures the rows whose age changed, one pass for all of them; waits while a scan or run is busy.</summary>
    private void RunPendingMinAgeRescans()
    {
        if (_minAgeRescanPending.Count == 0 || IsCleaning || !CanRescan())
            return;

        var rows = _minAgeRescanPending.Where(Items.Contains).ToList();
        _minAgeRescanPending.Clear();
        if (rows.Count > 0)
            _ = StartSubsetScanAsync(rows);
    }
}
