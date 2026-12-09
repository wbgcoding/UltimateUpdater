using UltimateUpdater.Models.Settings;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

/// <summary>The one-time "keep checking in the background?" question on the first close: when it is asked
/// and what each answer records. No window involved.</summary>
public class FirstCloseQuestionTests
{
    private static AutomationSettings Fresh() => new()
    {
        ScanSchedule = new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 24 },
    };

    [Fact]
    public void A_first_close_that_would_exit_asks()
    {
        Assert.True(FirstCloseQuestion.ShouldAsk(Fresh(), unattended: false, hidesInstead: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Every_answer_including_Esc_stops_the_question_from_coming_back(bool? answer)
    {
        var automation = Fresh();

        await FirstCloseQuestion.ApplyAnswer(answer, automation, () => Task.CompletedTask);

        Assert.True(automation.BackgroundQuestionAsked);
        Assert.False(FirstCloseQuestion.ShouldAsk(automation, unattended: false, hidesInstead: false));
    }

    [Fact]
    public async Task Yes_turns_background_tasks_on_and_runs_the_sync()
    {
        var automation = Fresh();
        var syncs = 0;

        await FirstCloseQuestion.ApplyAnswer(true, automation, () =>
        {
            syncs++;
            Assert.True(automation.BackgroundTasks, "the sync reads the setting, so it has to be on before the sync runs");
            return Task.CompletedTask;
        });

        Assert.True(automation.BackgroundTasks);
        Assert.Equal(1, syncs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task No_and_Esc_leave_background_tasks_off_and_skip_the_sync(bool? answer)
    {
        var automation = Fresh();
        var syncs = 0;

        await FirstCloseQuestion.ApplyAnswer(answer, automation, () =>
        {
            syncs++;
            return Task.CompletedTask;
        });

        Assert.False(automation.BackgroundTasks);
        Assert.Equal(0, syncs);
    }

    [Fact]
    public async Task A_sync_that_never_finishes_holds_the_exit_for_the_cap_only()
    {
        var automation = Fresh();
        var started = DateTime.UtcNow;

        await FirstCloseQuestion.ApplyAnswer(
            true, automation, () => new TaskCompletionSource().Task, cap: TimeSpan.FromMilliseconds(150));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
        Assert.True(automation.BackgroundTasks);
    }

    [Fact]
    public async Task A_sync_that_throws_does_not_break_the_answer()
    {
        var automation = Fresh();

        await FirstCloseQuestion.ApplyAnswer(true, automation, () => Task.FromException(new InvalidOperationException("x")));

        Assert.True(automation.BackgroundTasks);
        Assert.True(automation.BackgroundQuestionAsked);
    }

    [Fact]
    public void The_cap_is_five_seconds() =>
        Assert.Equal(TimeSpan.FromSeconds(5), FirstCloseQuestion.SyncCap);

    [Fact]
    public void A_schedule_that_is_off_asks_nothing()
    {
        var automation = Fresh();
        automation.ScanSchedule.Kind = ScheduleKind.Off;

        Assert.False(FirstCloseQuestion.ShouldAsk(automation, unattended: false, hidesInstead: false));
    }

    [Fact]
    public void An_unattended_run_asks_nothing() =>
        Assert.False(FirstCloseQuestion.ShouldAsk(Fresh(), unattended: true, hidesInstead: false));

    [Fact]
    public void A_close_that_only_hides_the_window_asks_nothing() =>
        Assert.False(FirstCloseQuestion.ShouldAsk(Fresh(), unattended: false, hidesInstead: true));

    [Fact]
    public void Background_tasks_already_on_ask_nothing()
    {
        var automation = Fresh();
        automation.BackgroundTasks = true;

        Assert.False(FirstCloseQuestion.ShouldAsk(automation, unattended: false, hidesInstead: false));
    }
}
