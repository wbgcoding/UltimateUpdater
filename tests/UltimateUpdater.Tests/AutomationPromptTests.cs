using System.Globalization;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.ViewModels.Automation;

namespace UltimateUpdater.Tests;

/// <summary>The prompt's answer is given once, the hour counts as "not now", and prompts and the busy wait come one after the other.</summary>
public sealed class AutomationPromptTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
    private static readonly CultureInfo English = new("en");

    private static AutomationPromptViewModel Prompt(HandDrivenTimeProvider? clock = null, int lines = 2) =>
        AutomationPromptViewModel.ForUpdates(
            [.. Enumerable.Range(1, lines).Select(i => new PromptLine($"App {i}", "1 to 2", false))], clock, English);

    [Fact]
    public async Task The_first_answer_wins_and_later_ones_change_nothing()
    {
        var viewModel = Prompt();

        viewModel.AcceptCommand.Execute(null);
        viewModel.PostponeCommand.Execute(null);

        Assert.Equal(PromptChoice.Primary, await viewModel.Result);
    }

    [Theory]
    [InlineData(PromptChoice.Later)]
    [InlineData(PromptChoice.OpenApp)]
    public async Task Each_button_gives_its_own_answer(PromptChoice choice)
    {
        var viewModel = Prompt();

        (choice == PromptChoice.Later ? viewModel.PostponeCommand : viewModel.OpenAppCommand).Execute(null);

        Assert.Equal(choice, await viewModel.Result);
    }

    [Fact]
    public async Task A_window_closed_by_hand_counts_as_not_now()
    {
        var viewModel = Prompt();

        viewModel.Dismiss();

        Assert.Equal(PromptChoice.Later, await viewModel.Result);
    }

    [Fact]
    public async Task After_an_hour_without_an_answer_the_prompt_counts_as_not_now()
    {
        var clock = new HandDrivenTimeProvider(Start);
        var viewModel = Prompt(clock);

        clock.Advance(TimeSpan.FromMinutes(59));
        viewModel.Tick();
        Assert.False(viewModel.Result.IsCompleted);

        clock.Advance(TimeSpan.FromMinutes(1));
        viewModel.Tick();
        Assert.Equal(PromptChoice.Later, await viewModel.Result);
    }

    [Fact]
    public void The_footer_counts_the_minutes_down_and_goes_quiet_in_the_last_one()
    {
        var clock = new HandDrivenTimeProvider(Start);
        var viewModel = Prompt(clock);

        Assert.Equal("Closes by itself in 60 minutes.", viewModel.AutoCloseText);

        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal("Closes by itself in 50 minutes.", viewModel.AutoCloseText);

        clock.Advance(TimeSpan.FromMinutes(49));
        Assert.Equal(string.Empty, viewModel.AutoCloseText);
        Assert.False(viewModel.ShowAutoClose);
    }

    [Fact]
    public void The_sentence_follows_the_number_of_updates()
    {
        Assert.Equal("Found 1 update that matches your automatic update settings.", Prompt(lines: 1).Text);
        Assert.Equal("Found 3 updates that match your automatic update settings.", Prompt(lines: 3).Text);
    }

    [Fact]
    public async Task A_second_prompt_waits_until_the_first_is_answered()
    {
        var service = new AutomationPromptService(() => false);
        var shown = new List<string>();
        service.ShowOverride = viewModel => shown.Add(viewModel.Title);
        var first = Prompt();
        var second = AutomationPromptViewModel.ForCleanup("Weekly", "1 GB", [], culture: English);

        var firstAnswer = service.AskAsync(first);
        var secondAnswer = service.AskAsync(second);
        await Task.Delay(100);
        Assert.Equal(["Updates ready"], shown);

        first.AcceptCommand.Execute(null);
        Assert.Equal(PromptChoice.Primary, await firstAnswer);
        await Task.Delay(100);
        Assert.Equal(["Updates ready", "Cleanup ready"], shown);

        second.PostponeCommand.Execute(null);
        Assert.Equal(PromptChoice.Later, await secondAnswer);
    }

    [Fact]
    public async Task The_window_is_not_shown_while_the_user_is_busy()
    {
        var busy = true;
        var polls = 0;
        var service = new AutomationPromptService(
            () => busy,
            (_, _) =>
            {
                polls++;
                if (polls == 3)
                    busy = false;
                return Task.CompletedTask;
            });
        var shownAfterPolls = -1;
        var viewModel = Prompt();
        service.ShowOverride = vm =>
        {
            shownAfterPolls = polls;
            vm.AcceptCommand.Execute(null);
        };

        var answer = await service.AskAsync(viewModel);

        Assert.Equal(PromptChoice.Primary, answer);
        Assert.Equal(3, shownAfterPolls);
    }

    [Fact]
    public async Task A_cancelled_wait_shows_nothing_and_counts_as_not_now()
    {
        using var cancel = new CancellationTokenSource();
        var service = new AutomationPromptService(() => true, async (delay, token) => await Task.Delay(delay, token));
        var shown = false;
        service.ShowOverride = _ => shown = true;

        var answer = service.AskAsync(Prompt(), cancel.Token);
        cancel.Cancel();

        Assert.Equal(PromptChoice.Later, await answer);
        Assert.False(shown);
    }

    private static AutomationPromptViewModel AdminPrompt(
        IEnumerable<AdminSkippedEntry> entries, Dictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>> grants) =>
        AutomationPromptViewModel.ForAdminSkipped([.. entries], grants, culture: English);

    [Fact]
    public async Task Each_source_gets_exactly_its_own_entries_when_the_grant_is_given()
    {
        AdminSkippedEntry[] entries =
        [
            new("7-Zip", "23.01 to 24.05", "updates", "winget:7zip"),
            new("Windows Update leftovers", "3.4 GB", "cleanup"),
            new("Git", "2.53 to 2.54", "updates", "winget:git"),
            new("Nightly job", "Task", "task"),
        ];
        var received = new Dictionary<string, List<string>>();
        Func<IReadOnlyList<AdminSkippedEntry>, Task> Grant(string source) => got =>
        {
            received[source] = [.. got.Select(entry => entry.Name)];
            Assert.All(got, entry => Assert.Equal(source, entry.SourceKey));
            return Task.CompletedTask;
        };

        using var viewModel = AdminPrompt(entries, new() { ["updates"] = Grant("updates"), ["cleanup"] = Grant("cleanup"), ["task"] = Grant("task") });
        await viewModel.RunGrantsAsync();

        Assert.Equal(["7-Zip", "Git"], received["updates"]);
        Assert.Equal(["Windows Update leftovers"], received["cleanup"]);
        Assert.Equal(["Nightly job"], received["task"]);
    }

    [Fact]
    public async Task A_failing_source_is_reported_and_does_not_stop_the_others()
    {
        var ran = new List<string>();
        using var viewModel = AdminPrompt(
            [new("A", "x", "first"), new("B", "y", "second")],
            new()
            {
                ["first"] = _ => throw new InvalidOperationException("boom"),
                ["second"] = got => { ran.Add(got[0].Name); return Task.CompletedTask; },
            });
        var errors = new List<string>();

        await viewModel.RunGrantsAsync((source, _) => errors.Add(source));

        Assert.Equal(["B"], ran);
        Assert.Equal(["first"], errors);
    }

    [Fact]
    public void The_admin_prompt_lists_every_entry_marked_as_needing_admin_and_has_its_own_texts()
    {
        using var one = AdminPrompt([new("7-Zip", "1 to 2", "updates")], []);
        using var two = AdminPrompt([new("7-Zip", "1 to 2", "updates"), new("Temp", "1 GB", "cleanup")], []);

        Assert.Equal(PromptKind.AdminSkipped, two.Kind);
        Assert.False(two.ShowOpenApp);
        Assert.All(two.Lines, line => Assert.True(line.NeedsAdmin));
        Assert.Equal("Give admin rights now", two.PrimaryText);
        Assert.Equal("Dismiss", two.LaterText);
        Assert.StartsWith("2 steps were skipped", two.Text);
        Assert.StartsWith("1 step was skipped", one.Text);
    }

    [Fact]
    public async Task Dismissing_the_admin_prompt_runs_nothing()
    {
        var ran = false;
        using var viewModel = AdminPrompt([new("A", "x", "s")], new() { ["s"] = _ => { ran = true; return Task.CompletedTask; } });

        viewModel.PostponeCommand.Execute(null);

        Assert.Equal(PromptChoice.Later, await viewModel.Result);
        Assert.False(ran);
    }
}
