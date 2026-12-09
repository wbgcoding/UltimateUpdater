namespace UltimateUpdater.ViewModels.Main;

// "Try again" on a failed entry of the history window: the entry queues the table's own row again.
public partial class MainViewModel
{
    /// <summary>The table row a failed history entry can be retried through, or null. The update has to be still listed with the same target version the entry tried for, and the row has to accept an install right now (not ignored, snoozed or already queued or running); a package whose row is gone, or has moved on to a newer version, has nothing left to retry.</summary>
    internal UpdateRowViewModel? FindRowForHistory(HistoryEntry entry)
    {
        if (entry.Action != "install" || entry.IsRollback || string.IsNullOrEmpty(entry.ToVersion))
            return null;

        var row = FindRow(entry.SourceId, entry.ItemId);
        if (row is null
            || !string.Equals(row.Item.AvailableVersion, entry.ToVersion, StringComparison.Ordinal)
            || !row.Item.CanInstall
            || row.IsIgnored
            || row.IsSnoozed
            || row.InstallState is RowInstallState.Queued or RowInstallState.Running)
        {
            return null;
        }

        return row;
    }

    /// <summary>Queues the row through the same path as the row's own "Try again", ticks nothing else, and brings the main window to the front so the run is seen.</summary>
    internal void TryAgainFromHistory(UpdateRowViewModel row)
    {
        ((IRowActions)this).InstallSingle(row);
        OpenAppRequested?.Invoke();
    }
}
