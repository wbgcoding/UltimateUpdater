#if DEBUG
namespace UltimateUpdater.Review;

/// <summary>A clock that stands still until a scene moves it by hand, and whose timers never fire: a countdown shot looks the same on every run.</summary>
internal sealed class FrozenTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new IdleTimer();

    public void Advance(TimeSpan by) => _now += by;

    private sealed class IdleTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
#endif
