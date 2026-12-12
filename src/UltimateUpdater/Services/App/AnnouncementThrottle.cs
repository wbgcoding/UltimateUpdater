namespace UltimateUpdater.Services.App;

/// <summary>
/// Decides how often a long run may speak its progress to a screen reader: on the first finished item, then at most
/// every ten seconds or whenever the finished share crosses the next quarter. Results never go through it: a run's end
/// is always announced. One instance per run, <see cref="Reset"/> at its start.
/// </summary>
public sealed class AnnouncementThrottle(TimeProvider? clock = null)
{
    /// <summary>Longest silence between two progress announcements while the share stays inside one quarter.</summary>
    public static readonly TimeSpan MaxSilence = TimeSpan.FromSeconds(10);

    private const int StepPercent = 25;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateTimeOffset? _lastAt;
    private int _lastStep = -1;

    /// <summary>Forgets the last announcement, so the next run starts with its first item again.</summary>
    public void Reset()
    {
        _lastAt = null;
        _lastStep = -1;
    }

    /// <summary>Same as the overload with a time, reading the clock of this throttle.</summary>
    public bool ShouldAnnounceProgress(int done, int total) => ShouldAnnounceProgress(done, total, _clock.GetUtcNow());

    /// <summary>True when this progress figure is worth speaking. A true answer counts as announced.</summary>
    public bool ShouldAnnounceProgress(int done, int total, DateTimeOffset now)
    {
        // Nothing finished yet (or no run at all): there is no news.
        if (done <= 0 || total <= 0)
            return false;

        var step = Math.Min(done, total) * 100 / total / StepPercent;
        var first = _lastAt is null;
        if (!first && step <= _lastStep && now - _lastAt < MaxSilence)
            return false;

        _lastAt = now;
        _lastStep = step;
        return true;
    }
}
