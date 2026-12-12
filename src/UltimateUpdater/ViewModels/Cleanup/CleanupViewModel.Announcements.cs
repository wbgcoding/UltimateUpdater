namespace UltimateUpdater.ViewModels.Cleanup;

// Screen reader announcements of a cleanup run: progress by finished targets, the freed size at the end.
public partial class CleanupViewModel
{
    /// <summary>Raised on the UI thread with a short text for a screen reader; <c>important</c> marks a result that must not be dropped.</summary>
    public event Action<string, bool>? Announcement;

    private readonly AnnouncementThrottle _progressThrottle = new();

    /// <summary>Called on every ring refresh of a run; speaks the number of finished targets only when the throttle allows. The last target is left to the result line.</summary>
    private void AnnounceCleanProgress(IReadOnlyList<CleanupItemViewModel> items)
    {
        var done = items.Count(i => i.IsDone);
        if (done >= items.Count || !_progressThrottle.ShouldAnnounceProgress(done, items.Count))
            return;

        Announcement?.Invoke(string.Format(Loc["AnnounceProgress"], done, items.Count), false);
    }

    /// <summary>The result line of a run, also for one that was stopped (what it freed until then).</summary>
    private void AnnounceCleanFinished() =>
        Announcement?.Invoke(string.Format(Loc["AnnounceCleanupFinished"], ByteSize.Format(FreedBytes)), true);
}
