namespace UltimateUpdater.Tests;

/// <summary>A clock the test moves by hand; its timer never fires on its own, <see cref="Advance"/> is what ticks.</summary>
internal sealed class HandDrivenTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NoTimer();

    public void Advance(TimeSpan by) => _now += by;

    private sealed class NoTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public class PowerActionCountdownViewModelTests
{
    private static (PowerActionCountdownViewModel ViewModel, HandDrivenTimeProvider Clock, List<bool> Results) Create(PowerAction action = PowerAction.Restart)
    {
        var clock = new HandDrivenTimeProvider(new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.Zero));
        var viewModel = new PowerActionCountdownViewModel(action, "Git", clock);
        var results = new List<bool>();
        viewModel.Finished += results.Add;
        return (viewModel, clock, results);
    }

    [Fact]
    public void Counts_down_from_five_minutes()
    {
        var (viewModel, clock, results) = Create();
        Assert.Equal(TimeSpan.FromMinutes(5), viewModel.Remaining);

        clock.Advance(TimeSpan.FromSeconds(90));
        viewModel.Tick();

        Assert.Equal(TimeSpan.FromSeconds(210), viewModel.Remaining);
        Assert.Empty(results);
    }

    [Fact]
    public void Reaching_zero_finishes_with_execute_once()
    {
        var (viewModel, clock, results) = Create();

        clock.Advance(TimeSpan.FromMinutes(5));
        viewModel.Tick();
        clock.Advance(TimeSpan.FromMinutes(1));
        viewModel.Tick();
        viewModel.CancelCommand.Execute(null);

        Assert.Equal(TimeSpan.Zero, viewModel.Remaining);
        Assert.Equal([true], results);
    }

    [Fact]
    public void Cancel_finishes_without_execute()
    {
        var (viewModel, clock, results) = Create();

        viewModel.CancelCommand.Execute(null);
        clock.Advance(TimeSpan.FromMinutes(6));
        viewModel.Tick();
        viewModel.ConfirmNowCommand.Execute(null);

        Assert.Equal([false], results);
    }

    [Fact]
    public void Confirming_now_finishes_with_execute_at_once()
    {
        var (viewModel, _, results) = Create(PowerAction.Shutdown);

        viewModel.ConfirmNowCommand.Execute(null);

        Assert.Equal([true], results);
    }

    [Theory]
    [InlineData(300, "5:00")]
    [InlineData(299, "4:59")]
    [InlineData(61, "1:01")]
    [InlineData(59, "0:59")]
    [InlineData(1, "0:01")]
    [InlineData(0, "0:00")]
    public void Remaining_text_is_minutes_and_seconds(int secondsLeft, string expected)
    {
        var (viewModel, clock, _) = Create();

        clock.Advance(TimeSpan.FromSeconds(300 - secondsLeft));
        viewModel.Tick();

        Assert.Equal(expected, viewModel.RemainingText);
    }

    [Fact]
    public void Start_begins_the_full_countdown_whatever_time_passed_since_the_view_model_was_made()
    {
        var (viewModel, clock, results) = Create();

        clock.Advance(TimeSpan.FromMinutes(6));
        viewModel.Start();
        viewModel.Tick();

        Assert.Equal(TimeSpan.FromMinutes(5), viewModel.Remaining);
        Assert.Empty(results);

        clock.Advance(TimeSpan.FromMinutes(5));
        viewModel.Tick();
        Assert.Equal([true], results);
    }

    [Fact]
    public void An_answer_before_a_late_subscriber_is_readable_as_the_outcome()
    {
        var clock = new HandDrivenTimeProvider(new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.Zero));
        var viewModel = new PowerActionCountdownViewModel(PowerAction.Restart, "Git", clock);
        Assert.Null(viewModel.Outcome);

        viewModel.ConfirmNowCommand.Execute(null);
        viewModel.Start();

        Assert.True(viewModel.Outcome);
    }

    [Fact]
    public void The_texts_follow_the_action()
    {
        var restart = Create(PowerAction.Restart).ViewModel;
        var shutdown = Create(PowerAction.Shutdown).ViewModel;

        Assert.NotEqual(restart.TitleText, shutdown.TitleText);
        Assert.NotEqual(restart.ConfirmText, shutdown.ConfirmText);
        Assert.Contains("5:00", restart.BodyText);
        Assert.Contains("Git", restart.ReasonText);
    }
}
