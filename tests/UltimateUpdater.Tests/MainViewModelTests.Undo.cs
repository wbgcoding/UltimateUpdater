namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    /// <summary>A clock whose timers fire only when the test moves time forward.</summary>
    private sealed class FiringClock : TimeProvider
    {
        private readonly List<FiringTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 6, 20, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FiringTimer(callback, state, _now + dueTime);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.Where(t => !t.Disposed && t.DueAt <= _now).ToList())
            {
                timer.Dispose();
                timer.Fire();
            }
        }

        private sealed class FiringTimer(TimerCallback callback, object? state, DateTimeOffset dueAt) : ITimer
        {
            public DateTimeOffset DueAt { get; } = dueAt;

            public bool Disposed { get; private set; }

            public void Fire() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => Disposed = true;

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }

    private static (MainViewModel ViewModel, List<UpdateRowViewModel> Rows, FiringClock Clock) UndoRows()
    {
        var (viewModel, rows) = FiveRows();
        var clock = new FiringClock();
        viewModel.UndoClock = clock;
        return (viewModel, rows, clock);
    }

    [Fact]
    public void Undo_removes_only_the_added_keys()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows, _) = UndoRows();
            var settings = viewModel.CurrentSettings;
            settings.Excludes.Add("npm:other@9.9");

            viewModel.IgnoreCommand.Execute(rows[1]);
            Assert.Contains("npm:b@2.0", settings.Excludes);
            Assert.True(viewModel.ShowUndo);

            viewModel.UndoCommand.Execute(null);

            Assert.DoesNotContain("npm:b@2.0", settings.Excludes);
            Assert.Contains("npm:other@9.9", settings.Excludes);
            Assert.False(rows[1].IsIgnored);
            Assert.False(viewModel.ShowUndo);
            Assert.Contains(rows[1], OnScreen(viewModel));
        });
    }

    [Fact]
    public void Undo_restores_a_cleared_snooze()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows, _) = UndoRows();
            var settings = viewModel.CurrentSettings;
            ((IRowActions)viewModel).Snooze(rows[1], "week");
            var until = settings.Snoozed["npm:b@2.0"];
            Assert.True(rows[1].IsSnoozed);

            viewModel.IgnoreCommand.Execute(rows[1]);
            Assert.False(settings.Snoozed.ContainsKey("npm:b@2.0"));

            viewModel.UndoCommand.Execute(null);

            Assert.Equal(until, settings.Snoozed["npm:b@2.0"]);
            Assert.True(rows[1].IsSnoozed);
            Assert.False(rows[1].IsIgnored);
            Assert.DoesNotContain("npm:b@2.0", settings.Excludes);
        });
    }

    [Fact]
    public void Bar_hides_after_eight_seconds()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows, clock) = UndoRows();

            viewModel.IgnoreCommand.Execute(rows[0]);
            Assert.True(viewModel.ShowUndo);
            Assert.Equal("Alpha 2.0 ignored.", viewModel.UndoText);

            clock.Advance(TimeSpan.FromSeconds(7));
            Assert.True(viewModel.ShowUndo);

            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.False(viewModel.ShowUndo);
            Assert.False(viewModel.UndoCommand.CanExecute(null));
        });
    }

    [Fact]
    public void New_action_replaces_the_bar()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows, clock) = UndoRows();
            var settings = viewModel.CurrentSettings;

            viewModel.IgnoreCommand.Execute(rows[0]);
            clock.Advance(TimeSpan.FromSeconds(5));
            viewModel.IgnoreCommand.Execute(rows[1]);

            // The first timer is gone with the first action: only 6 s into the second one the bar still shows.
            clock.Advance(TimeSpan.FromSeconds(6));
            Assert.True(viewModel.ShowUndo);

            viewModel.UndoCommand.Execute(null);
            Assert.False(rows[1].IsIgnored);
            Assert.True(rows[0].IsIgnored);
            Assert.Contains("npm:a@2.0", settings.Excludes);
        });
    }
}
