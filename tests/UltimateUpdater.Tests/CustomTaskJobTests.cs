using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.ViewModels.Automation;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>An own task on its own timer: ask first or not, the pinned-hash rule for tasks with admin rights, a missing task, a busy machine and what the balloon says.</summary>
public sealed class CustomTaskJobTests
{
    private static readonly Guid TaskId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private sealed class Harness
    {
        public FakeHeadlessCleanupRunner Runner { get; } = new();
        public bool Busy { get; set; }
        public bool RouteIsService { get; set; } = true;
        public PromptChoice Answer { get; set; } = PromptChoice.Primary;
        public CustomCleanupTask? Task { get; set; } = new() { Id = TaskId, Name = "Archive", SourceFolder = @"D:\Archive" };
        public string? Pinned { get; set; }
        public int Asked { get; private set; }
        public int Opened { get; private set; }
        public List<string> Missing { get; } = [];
        public List<(string Title, string Message)> Balloons { get; } = [];
        public List<IReadOnlyList<AdminSkippedEntry>> Offers { get; } = [];
        public IReadOnlyDictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>>? OfferedGrants { get; private set; }

        public CustomTaskJob Job(AutomationMode mode, string? taskId = null)
        {
            var timer = new CustomTaskTimer { TaskId = taskId ?? TaskId.ToString("D"), Mode = mode };
            var context = new AutomaticRunContext(
                new LoggingService(),
                () => Busy,
                () => RouteIsService ? BackgroundRoute.Service : BackgroundRoute.TaskScheduler,
                (prompt, _) =>
                {
                    Asked++;
                    prompt.Dispose();
                    return System.Threading.Tasks.Task.FromResult(Answer);
                },
                (title, message) => Balloons.Add((title, message)),
                (entries, grants, _) =>
                {
                    Offers.Add(entries);
                    OfferedGrants = grants;
                    return System.Threading.Tasks.Task.CompletedTask;
                },
                () => Opened++,
                _ => true);
            var support = new CustomTaskSupport(_ => Task, _ => Pinned, Missing.Add);
            return new CustomTaskJob(timer, Runner, context, support);
        }
    }

    [Fact]
    public void The_job_is_named_after_its_task_and_follows_the_timer_schedule()
    {
        var job = new Harness().Job(AutomationMode.Ask);

        Assert.Equal("task-" + TaskId.ToString("D"), job.Id);
    }

    [Fact]
    public async Task Automatic_mode_runs_the_task_once_in_the_background_and_says_what_it_did()
    {
        var harness = new Harness();
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Completed, files: 12, bytes: 2_000_000);

        Assert.True(await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None));

        var run = Assert.Single(harness.Runner.TaskRuns);
        Assert.Equal(TaskId, run.TaskId);
        Assert.True(run.BackgroundPriority);
        Assert.Equal(CleanupElevationPolicy.Never, run.Elevation);
        Assert.Equal(0, harness.Asked);
        Assert.Empty(harness.Runner.TaskPreviews);
        var balloon = Assert.Single(harness.Balloons);
        Assert.Contains("Archive", balloon.Message);
        Assert.Contains("12", balloon.Message);
    }

    [Fact]
    public async Task Ask_mode_measures_first_and_runs_only_after_the_click_with_the_usual_prompt()
    {
        var harness = new Harness();
        harness.Runner.TaskPreview = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Completed, files: 3, bytes: 900);
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Completed, files: 3, bytes: 900);

        Assert.True(await harness.Job(AutomationMode.Ask).RunAsync(CancellationToken.None));

        Assert.Equal(1, harness.Asked);
        Assert.Single(harness.Runner.TaskPreviews);
        var run = Assert.Single(harness.Runner.TaskRuns);
        Assert.False(run.BackgroundPriority);
        Assert.Equal(CleanupElevationPolicy.PromptAllowed, run.Elevation);
    }

    [Theory]
    [InlineData(PromptChoice.Later)]
    [InlineData(PromptChoice.OpenApp)]
    public async Task Ask_mode_runs_nothing_when_the_user_does_not_agree(PromptChoice answer)
    {
        var harness = new Harness { Answer = answer };
        harness.Runner.TaskPreview = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Completed, files: 3, bytes: 900);

        Assert.True(await harness.Job(AutomationMode.Ask).RunAsync(CancellationToken.None));

        Assert.Single(harness.Runner.TaskPreviews);
        Assert.Empty(harness.Runner.TaskRuns);
        Assert.Equal(answer == PromptChoice.OpenApp ? 1 : 0, harness.Opened);
    }

    [Fact]
    public async Task Ask_mode_asks_when_the_preview_could_only_say_the_run_measures_itself()
    {
        var harness = new Harness();
        harness.Runner.TaskPreview = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Completed, measuredOnRun: true);
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Completed, files: 2, bytes: 50);

        Assert.True(await harness.Job(AutomationMode.Ask).RunAsync(CancellationToken.None));

        Assert.Equal(1, harness.Asked);
        Assert.Single(harness.Runner.TaskRuns);
    }

    [Fact]
    public async Task Ask_mode_does_not_ask_when_there_is_nothing_to_do()
    {
        var harness = new Harness();
        harness.Runner.TaskPreview = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.NothingSelected);

        Assert.True(await harness.Job(AutomationMode.Ask).RunAsync(CancellationToken.None));

        Assert.Equal(0, harness.Asked);
        Assert.Empty(harness.Runner.TaskRuns);
    }

    [Theory]
    [InlineData(AutomationMode.Ask)]
    [InlineData(AutomationMode.Automatic)]
    public async Task A_task_that_does_not_exist_is_never_run_and_is_flagged(AutomationMode mode)
    {
        var harness = new Harness { Task = null };

        Assert.True(await harness.Job(mode).RunAsync(CancellationToken.None));

        Assert.Empty(harness.Runner.TaskRuns);
        Assert.Empty(harness.Runner.TaskPreviews);
        Assert.Equal([TaskId.ToString("D")], harness.Missing);
    }

    [Fact]
    public async Task A_timer_with_an_id_that_is_no_guid_is_flagged_and_runs_nothing()
    {
        var harness = new Harness();

        Assert.True(await harness.Job(AutomationMode.Automatic, "not-a-guid").RunAsync(CancellationToken.None));

        Assert.Empty(harness.Runner.TaskRuns);
        Assert.Equal(["not-a-guid"], harness.Missing);
    }

    [Fact]
    public async Task A_task_the_runner_does_not_know_any_more_is_flagged_too()
    {
        var harness = new Harness();
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.ProfileNotFound);

        Assert.True(await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None));

        Assert.Single(harness.Missing);
        Assert.Empty(harness.Balloons);
    }

    [Fact]
    public async Task A_busy_machine_or_gate_leaves_the_job_due()
    {
        var busy = new Harness { Busy = true };
        Assert.False(await busy.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None));
        Assert.Empty(busy.Runner.TaskRuns);

        var gate = new Harness();
        gate.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Busy);
        Assert.False(await gate.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None));
        Assert.Empty(gate.Balloons);
    }

    [Fact]
    public async Task A_refused_report_shows_the_text_of_its_reason()
    {
        var harness = new Harness();
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(
            CleanupRunOutcome.Failed, refused: "CustomTaskPathMissing");

        await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        var balloon = Assert.Single(harness.Balloons);
        Assert.Contains(UltimateUpdater.Resources.Strings.Get("CustomTaskPathMissing"), balloon.Message);
    }

    [Fact]
    public async Task A_run_that_did_nothing_stays_quiet()
    {
        var harness = new Harness();
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.NothingSelected);

        Assert.True(await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None));

        Assert.Empty(harness.Balloons);
    }

    [Fact]
    public async Task An_elevated_task_with_a_matching_pin_is_offered_because_the_service_helper_refuses_own_tasks()
    {
        var harness = new Harness();
        harness.Task!.RunElevated = true;
        harness.Pinned = CustomTaskDefinitionHash.Compute(harness.Task);
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Completed, files: 1, bytes: 10);

        await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        // The helper the service starts refuses the own-task job kind (ViaServiceGate): sending the run would end as a
        // failure on every tick, so the task goes to the one-window offer and nothing runs unattended.
        Assert.Empty(harness.Runner.TaskRuns);
        var entry = Assert.Single(Assert.Single(harness.Offers));
        Assert.Equal(TaskId.ToString("D"), entry.ItemId);
        Assert.Empty(harness.Balloons);
    }

    [Fact]
    public async Task An_elevated_task_without_the_service_is_left_out_and_offered_in_one_window()
    {
        var harness = new Harness { RouteIsService = false };
        harness.Task!.RunElevated = true;
        harness.Pinned = CustomTaskDefinitionHash.Compute(harness.Task);

        await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        Assert.Empty(harness.Runner.TaskRuns);
        var entry = Assert.Single(Assert.Single(harness.Offers));
        Assert.Equal("Archive", entry.Name);
        Assert.Equal(TaskId.ToString("D"), entry.ItemId);
        Assert.Equal("task-" + TaskId.ToString("D"), entry.SourceKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_elevated_task_whose_approval_is_missing_or_stale_is_left_out(bool edited)
    {
        var harness = new Harness();
        harness.Task!.RunElevated = true;
        harness.Pinned = edited ? CustomTaskDefinitionHash.Compute(harness.Task) : null;
        if (edited)
            harness.Task.SourceFolder = @"C:\Windows";

        await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        Assert.Empty(harness.Runner.TaskRuns);
        Assert.Single(harness.Offers);
    }

    [Fact]
    public async Task The_admin_window_grant_runs_exactly_the_skipped_task_with_the_usual_prompt()
    {
        var harness = new Harness { RouteIsService = false };
        harness.Task!.RunElevated = true;
        var job = harness.Job(AutomationMode.Automatic);
        await job.RunAsync(CancellationToken.None);
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(CleanupRunOutcome.Completed, files: 2, bytes: 5);

        await harness.OfferedGrants![job.Id](harness.Offers[0]);

        var run = Assert.Single(harness.Runner.TaskRuns);
        Assert.Equal(TaskId, run.TaskId);
        Assert.False(run.BackgroundPriority);
        Assert.Equal(CleanupElevationPolicy.PromptAllowed, run.Elevation);
    }

    [Fact]
    public async Task A_helper_that_turned_the_elevated_run_down_sends_the_task_to_the_window()
    {
        var harness = new Harness();
        harness.Runner.TaskReportToReturn = FakeHeadlessCleanupRunner.TaskReport(
            CleanupRunOutcome.Stopped, refused: CleanupHeadlessRunner.AdminDeclinedReasonKey);

        await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        Assert.Single(harness.Offers);
        Assert.Empty(harness.Balloons);
    }

    [Fact]
    public void The_definition_hash_is_stable_lowercase_hex_and_follows_every_field_but_the_name()
    {
        CustomCleanupTask Make() => new() { Id = TaskId, Name = "A", SourceFolder = @"D:\Archive", NamePatterns = "*.log", AgeValue = 30 };

        var baseline = CustomTaskDefinitionHash.Compute(Make());

        Assert.Matches("^[0-9a-f]{64}$", baseline);
        Assert.Equal(baseline, CustomTaskDefinitionHash.Compute(Make()));

        var renamed = Make();
        renamed.Name = "Other name";
        renamed.CreatedAt = DateTimeOffset.UtcNow;
        Assert.Equal(baseline, CustomTaskDefinitionHash.Compute(renamed));

        var edits = new List<Action<CustomCleanupTask>>
        {
            task => task.SourceFolder = @"D:\Archive2",
            task => task.IncludeSubfolders = !task.IncludeSubfolders,
            task => task.AgeValue = 31,
            task => task.AgeValue = null,
            task => task.AgeValue = 0,
            task => task.AgeUnit = CustomTaskAgeUnit.Hours,
            task => task.NamePatterns = "*.tmp",
            task => task.LargerThanBytes = 1,
            task => task.SmallerThanBytes = 1,
            task => task.Action = CustomTaskAction.Delete,
            task => task.DestinationFolder = @"E:\Out",
            task => task.Zip = CustomTaskZipMode.PerFile,
            task => task.NamePattern = "{name}",
            task => task.RemoveEmptySubfolders = true,
            task => task.RunElevated = true,
            task => task.Id = Guid.NewGuid(),
        };
        foreach (var edit in edits)
        {
            var changed = Make();
            edit(changed);
            Assert.NotEqual(baseline, CustomTaskDefinitionHash.Compute(changed));
        }
    }

    [Fact]
    public void The_pins_answer_only_for_the_task_in_the_protected_config_and_fail_closed_on_trouble()
    {
        var hash = new string('a', 64);
        var config = new ServiceConfig { AdminScope = { CustomTasks = [new AdminTaskEntry { TaskId = TaskId.ToString("D"), Sha256 = hash }] } };

        Assert.Equal(hash, new AdminTaskPins(new LoggingService(), () => config).PinnedHash(TaskId));
        Assert.Null(new AdminTaskPins(new LoggingService(), () => config).PinnedHash(Guid.NewGuid()));
        Assert.Null(new AdminTaskPins(new LoggingService(), () => null).PinnedHash(TaskId));
        Assert.Null(new AdminTaskPins(new LoggingService(), () => throw new IOException("boom")).PinnedHash(TaskId));
    }
}
