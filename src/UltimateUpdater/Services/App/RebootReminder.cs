namespace UltimateUpdater.Services.App;

/// <summary>
/// One pending "remind me about the restart" timer. A single one-shot: scheduling again replaces the old one,
/// and it fires at most once. Not persisted on purpose: when the app is closed the reminder is gone, which is
/// fine because Windows itself keeps reminding about a pending restart.
/// </summary>
public sealed class RebootReminder(TimeProvider clock) : IDisposable
{
    /// <summary>The delay of "remind me in 1 hour".</summary>
    public static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>The local time of day "this evening" stands for.</summary>
    public static readonly TimeSpan EveningTime = TimeSpan.FromHours(20);

    /// <summary>After this local time of day the evening is too close, so "this evening" means tomorrow.</summary>
    public static readonly TimeSpan EveningCutoff = TimeSpan.FromHours(19);

    private readonly Lock _gate = new();
    private ITimer? _timer;
    private int _generation;

    /// <summary>When the pending reminder is due, null when none is set.</summary>
    public DateTimeOffset? DueAt { get; private set; }

    /// <summary>True while a reminder waits.</summary>
    public bool IsPending => DueAt is not null;

    /// <summary>20:00 local time today, or tomorrow at 20:00 once it is past 19:00.</summary>
    public static DateTimeOffset EveningAfter(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var day = local.TimeOfDay > EveningCutoff ? local.Date.AddDays(1) : local.Date;
        var wall = day + EveningTime;
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
    }

    /// <summary>Fires <paramref name="onDue"/> once at <paramref name="due"/> (right away when that is already past), replacing any earlier reminder. Runs on a timer thread.</summary>
    public void Schedule(DateTimeOffset due, Action onDue)
    {
        Cancel();
        DueAt = due;
        var delay = due - clock.GetUtcNow();
        if (delay < TimeSpan.Zero)
            delay = TimeSpan.Zero;

        var mine = _generation;
        _timer = clock.CreateTimer(_ =>
        {
            // A reminder that was replaced or cancelled meanwhile never fires.
            lock (_gate)
            {
                if (mine != _generation)
                    return;

                DueAt = null;
                _timer?.Dispose();
                _timer = null;
            }

            onDue();
        }, null, delay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Drops the pending reminder, if any.</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            _generation++;
            _timer?.Dispose();
            _timer = null;
            DueAt = null;
        }
    }

    public void Dispose() => Cancel();
}
