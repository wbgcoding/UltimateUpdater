namespace UltimateUpdater.ViewModels.Uninstall;

// Screen reader announcements of an uninstall run: progress by finished rows, the counts at the end.
public sealed partial class UninstallerViewModel
{
    /// <summary>Raised on the UI thread with a short text for a screen reader; <c>important</c> marks a result that must not be dropped.</summary>
    public event Action<string, bool>? Announcement;

    private readonly AnnouncementThrottle _progressThrottle = new();

    /// <summary>Called after every update of a running removal; speaks the finished rows only when the throttle allows. The last row is left to the result line.</summary>
    private void AnnounceUninstallProgress(IReadOnlyList<UninstallRowViewModel> rows)
    {
        var done = rows.Count(row => row.State is UninstallRowState.Removed or UninstallRowState.Failed
            or UninstallRowState.NeedsRestart or UninstallRowState.NotStarted);
        if (done >= rows.Count || !_progressThrottle.ShouldAnnounceProgress(done, rows.Count))
            return;

        Announcement?.Invoke(string.Format(Loc["AnnounceProgress"], done, rows.Count), false);
    }

    /// <summary>The result line of a run; a run that removed and failed nothing (stopped at once) says nothing.</summary>
    private void AnnounceUninstallFinished(IReadOnlyList<UninstallRowViewModel> rows)
    {
        var removed = rows.Count(row => row.State is UninstallRowState.Removed or UninstallRowState.NeedsRestart);
        var failed = rows.Count(row => row.State == UninstallRowState.Failed);
        if (removed + failed == 0)
            return;

        Announcement?.Invoke(string.Format(Loc["AnnounceUninstallFinished"], removed, failed), true);
    }
}
