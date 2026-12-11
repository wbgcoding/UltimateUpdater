namespace UltimateUpdater.ViewModels.Main;

// Screen reader announcements: what a search and an install say aloud without moving the focus. The window turns the event into a UI Automation notification.
public partial class MainViewModel
{
    /// <summary>Raised on the UI thread with a short text for a screen reader; <c>important</c> marks a result that must not be dropped, a plain progress note may be replaced by a newer one.</summary>
    public event Action<string, bool>? Announcement;

    private readonly AnnouncementThrottle _progressThrottle = new();

    private void Announce(string text, bool important) => Announcement?.Invoke(text, important);

    /// <summary>Called on every progress refresh of a running batch; speaks only when the throttle allows. The last item is left to the result line, which follows at once.</summary>
    private void AnnounceInstallProgress()
    {
        var total = InstallTotalCount;
        var done = InstallDoneCount;
        if (!IsInstalling || done >= total || !_progressThrottle.ShouldAnnounceProgress(done, total))
            return;

        Announce(string.Format(Loc["AnnounceProgress"], done, total), important: false);
    }

    /// <summary>One result line when a batch ended. A batch that finished no row (stopped at once) says nothing.</summary>
    private void AnnounceInstallFinished(IReadOnlyCollection<UpdateRowViewModel> batch)
    {
        var updated = batch.Count(r => r.InstallState == RowInstallState.Succeeded);
        var failed = batch.Count(r => r.InstallState == RowInstallState.Failed);
        if (updated + failed == 0)
            return;

        Announce(string.Format(Loc["AnnounceInstallFinished"], updated, failed), important: true);
    }

    /// <summary>One result line when a search ran to its clean end, with the number the headline shows.</summary>
    private void AnnounceScanFinished()
    {
        var total = VisibleUpdateCount(u => u.Item.CanInstall
            && (u.CanInstall || u.InstallState is RowInstallState.Queued or RowInstallState.Running));
        Announce(string.Format(Loc["AnnounceScanFinished"], total), important: true);
    }
}
