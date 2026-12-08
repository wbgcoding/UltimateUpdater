using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Automation;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A cleanup plan as a scheduled job: ask first or not, the service route for admin areas, the left-out areas offered in one window, a gone profile and a busy machine.</summary>
public sealed class AutoCleanupJobTests
{
    private const string ProfileId = "profile-1";

    private sealed class FakeRunner : IHeadlessCleanupRunner
    {
        public CleanupPreview Preview { get; set; } = new(CleanupRunOutcome.Completed, 0, [], [], null);
        public CleanupRunReport Report { get; set; } = new(CleanupRunOutcome.Completed, 0, 0, 0, [], [], TimeSpan.Zero);
        public List<CleanupRunRequest> Previews { get; } = [];
        public List<CleanupRunRequest> Runs { get; } = [];

        public Task<CleanupPreview> PreviewAsync(CleanupRunRequest request, CancellationToken cancellationToken)
        {
            Previews.Add(request);
            return Task.FromResult(Preview);
        }

        public Task<CleanupRunReport> RunAsync(CleanupRunRequest request, CancellationToken cancellationToken)
        {
            Runs.Add(request);
            return Task.FromResult(Report);
        }

        public Task<CustomTaskRunReport> PreviewCustomTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CustomTaskRunReport> RunCustomTaskAsync(Guid taskId, CancellationToken cancellationToken, bool backgroundPriority = true) =>
            throw new NotSupportedException();
    }

    private sealed class Harness
    {
        public FakeRunner Runner { get; } = new();
        public bool Busy { get; set; }
        public BackgroundRoute Route { get; set; } = BackgroundRoute.Service;
        public PromptChoice Answer { get; set; } = PromptChoice.Primary;
        public string? ProfileName { get; set; } = "Weekly";
        public int Asked { get; private set; }
        public int Opened { get; private set; }
        public List<(string Title, string Message)> Balloons { get; } = [];
        public List<IReadOnlyList<AdminSkippedEntry>> Offers { get; } = [];
        public IReadOnlyDictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>>? OfferedGrants { get; private set; }
        private readonly HashSet<string> _claimed = [];

        public AutoCleanupJob Job(AutomationMode mode)
        {
            var plan = new CleanupPlan { Id = "p1", ProfileId = ProfileId, Mode = mode };
            var context = new AutomaticRunContext(
                new LoggingService(),
                () => Busy,
                () => Route,
                (prompt, _) =>
                {
                    Asked++;
                    prompt.Dispose();
                    return Task.FromResult(Answer);
                },
                (title, message) => Balloons.Add((title, message)),
                (entries, grants, _) =>
                {
                    Offers.Add(entries);
                    OfferedGrants = grants;
                    return Task.CompletedTask;
                },
                () => Opened++,
                key => _claimed.Add(key));
            return new AutoCleanupJob(plan, Runner, context, _ => ProfileName, id => "Area " + id);
        }
    }

    private static CleanupRunReport Report(CleanupRunOutcome outcome, long freed = 0, params string[] needAdmin) =>
        new(outcome, freed, 0, 0, [], [.. needAdmin.Select(id => new CleanupNotDoneTarget(id, CleanupHeadlessRunner.NeedsAdminReasonKey))], TimeSpan.Zero);

    private static CleanupPreview PreviewWith(long bytes) =>
        new(
            CleanupRunOutcome.Completed,
            bytes,
            [new CleanupPreviewRow("temp", "Temp", bytes, false, true)],
            [],
            null);

    [Fact]
    public void The_job_is_named_after_its_plan_and_follows_the_plan_schedule()
    {
        var job = new Harness().Job(AutomationMode.Ask);

        Assert.Equal("cleanup-p1", job.Id);
        Assert.Equal(ScheduleKind.Weekly, job.Schedule.Kind);
    }

    [Fact]
    public async Task Automatic_mode_through_the_service_cleans_with_the_service_only_policy_and_no_window()
    {
        var harness = new Harness { Route = BackgroundRoute.Service };
        harness.Runner.Report = Report(CleanupRunOutcome.Completed, 5_000_000);

        var done = await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        Assert.True(done);
        var run = Assert.Single(harness.Runner.Runs);
        Assert.Equal(CleanupElevationPolicy.ServiceOnly, run.Elevation);
        Assert.Equal(ProfileId, run.ProfileId);
        Assert.True(run.BackgroundPriority);
        Assert.Equal(0, harness.Asked);
        Assert.Empty(harness.Runner.Previews);
        Assert.Single(harness.Balloons);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Automatic_mode_without_the_service_never_asks_for_admin_rights(bool taskScheduler)
    {
        var harness = new Harness { Route = taskScheduler ? BackgroundRoute.TaskScheduler : BackgroundRoute.InProcess };

        await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        Assert.Equal(CleanupElevationPolicy.Never, Assert.Single(harness.Runner.Runs).Elevation);
    }

    [Fact]
    public async Task Areas_left_out_for_want_of_admin_rights_are_offered_in_one_window_that_cleans_only_them()
    {
        var harness = new Harness { Route = BackgroundRoute.TaskScheduler };
        harness.Runner.Report = Report(CleanupRunOutcome.CompletedWithSkips, 1_000, "winsxs", "winsxs", "logs");

        await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        var entries = Assert.Single(harness.Offers);
        Assert.Equal(["winsxs", "logs"], entries.Select(entry => entry.ItemId));
        Assert.Equal(["Area winsxs", "Area logs"], entries.Select(entry => entry.Name));
        Assert.All(entries, entry => Assert.Equal("cleanup-p1", entry.SourceKey));

        harness.Runner.Report = Report(CleanupRunOutcome.Completed, 9_000);
        await harness.OfferedGrants!["cleanup-p1"](entries);

        var grant = harness.Runner.Runs[^1];
        Assert.Equal(["winsxs", "logs"], grant.TargetIds);
        Assert.Null(grant.ProfileId);
        Assert.Equal(CleanupElevationPolicy.PromptAllowed, grant.Elevation);
    }

    [Fact]
    public async Task A_run_that_left_nothing_out_offers_no_window()
    {
        var harness = new Harness();
        harness.Runner.Report = Report(CleanupRunOutcome.Completed, 100);

        await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None);

        Assert.Empty(harness.Offers);
    }

    [Fact]
    public async Task A_run_that_freed_nothing_stays_quiet()
    {
        var harness = new Harness();
        harness.Runner.Report = Report(CleanupRunOutcome.Completed, 0);

        Assert.True(await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None));

        Assert.Empty(harness.Balloons);
    }

    [Fact]
    public async Task Ask_mode_measures_first_and_cleans_only_after_the_click_with_the_usual_prompt_allowed()
    {
        var harness = new Harness { Answer = PromptChoice.Primary };
        harness.Runner.Preview = PreviewWith(40_000_000);
        harness.Runner.Report = Report(CleanupRunOutcome.Completed, 40_000_000);

        Assert.True(await harness.Job(AutomationMode.Ask).RunAsync(CancellationToken.None));

        Assert.Equal(1, harness.Asked);
        Assert.Equal(CleanupElevationPolicy.PromptAllowed, Assert.Single(harness.Runner.Previews).Elevation);
        var run = Assert.Single(harness.Runner.Runs);
        Assert.Equal(CleanupElevationPolicy.PromptAllowed, run.Elevation);
        Assert.False(run.BackgroundPriority);
        Assert.Single(harness.Balloons);
    }

    [Theory]
    [InlineData(PromptChoice.Later)]
    [InlineData(PromptChoice.OpenApp)]
    public async Task Ask_mode_cleans_nothing_when_the_user_does_not_agree(PromptChoice answer)
    {
        var harness = new Harness { Answer = answer };
        harness.Runner.Preview = PreviewWith(1_000);

        Assert.True(await harness.Job(AutomationMode.Ask).RunAsync(CancellationToken.None));

        Assert.Empty(harness.Runner.Runs);
        Assert.Equal(answer == PromptChoice.OpenApp ? 1 : 0, harness.Opened);
    }

    [Fact]
    public async Task Ask_mode_does_not_ask_when_there_is_nothing_to_clean()
    {
        var harness = new Harness();
        harness.Runner.Preview = new CleanupPreview(CleanupRunOutcome.NothingSelected, 0, [], [], null);

        Assert.True(await harness.Job(AutomationMode.Ask).RunAsync(CancellationToken.None));

        Assert.Equal(0, harness.Asked);
        Assert.Empty(harness.Runner.Runs);
    }

    [Fact]
    public async Task A_job_stays_due_while_other_work_is_running_and_touches_nothing()
    {
        var harness = new Harness { Busy = true };

        Assert.False(await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None));

        Assert.Empty(harness.Runner.Runs);
        Assert.Empty(harness.Runner.Previews);
    }

    [Fact]
    public async Task A_job_stays_due_when_the_cleanup_gate_is_taken()
    {
        var harness = new Harness();
        harness.Runner.Report = Report(CleanupRunOutcome.Busy);

        Assert.False(await harness.Job(AutomationMode.Automatic).RunAsync(CancellationToken.None));

        Assert.Empty(harness.Balloons);
    }

    [Theory]
    [InlineData(AutomationMode.Ask)]
    [InlineData(AutomationMode.Automatic)]
    public async Task A_plan_whose_profile_is_gone_runs_nothing_and_says_so_once(AutomationMode mode)
    {
        var harness = new Harness { ProfileName = null };
        var job = harness.Job(mode);

        Assert.True(await job.RunAsync(CancellationToken.None));
        Assert.True(await job.RunAsync(CancellationToken.None));

        Assert.Empty(harness.Runner.Runs);
        Assert.Empty(harness.Runner.Previews);
        Assert.Single(harness.Balloons);
    }
}
