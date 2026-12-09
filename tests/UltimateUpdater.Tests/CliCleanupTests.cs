using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cli;

namespace UltimateUpdater.Tests;

/// <summary>The command line's <c>--cleanup</c>: the profile is found by id or name, the run goes through the headless runner with the prompt allowed, and the report is printed line by line.</summary>
public sealed class CliCleanupTests : IDisposable
{
    private readonly CliTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private sealed class FakeRunner(CleanupRunReport report) : IHeadlessCleanupRunner
    {
        public List<CleanupRunRequest> Requests { get; } = [];

        public Task<CleanupRunReport> RunAsync(CleanupRunRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(report);
        }

        public Task<CleanupPreview> PreviewAsync(CleanupRunRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CustomTaskRunReport> PreviewCustomTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CustomTaskRunReport> RunCustomTaskAsync(
            Guid taskId, CancellationToken cancellationToken, bool backgroundPriority = true,
            CleanupElevationPolicy elevation = CleanupElevationPolicy.PromptAllowed) =>
            throw new NotSupportedException();
    }

    private static CleanupRunReport Report(
        CleanupRunOutcome outcome, long freed = 0, string[]? done = null, params CleanupNotDoneTarget[] notDone) =>
        new(outcome, freed, 0, 0, done ?? [], notDone, TimeSpan.FromSeconds(1));

    private CliRunner Runner(IHeadlessCleanupRunner runner) => new(_kit.Output, _kit.Logging, new CliServices
    {
        Settings = _kit.Settings,
        Profiles = new CleanupProfileStore(_kit.Settings, _kit.Logging),
        Cleanup = runner,
    });

    [Fact]
    public async Task Profile_by_id_and_by_name()
    {
        var fake = new FakeRunner(Report(CleanupRunOutcome.Completed, 1024, ["temp"]));
        var runner = Runner(fake);
        var standardName = new CleanupProfileStore(_kit.Settings, _kit.Logging).Find("standard")!.Name;

        Assert.Equal(CliRunner.ExitDone, await _kit.RunAsync(runner, "--cleanup", "standard"));
        Assert.Equal(CliRunner.ExitDone, await _kit.RunAsync(runner, "--cleanup", standardName.ToUpperInvariant()));

        Assert.Equal(["standard", "standard"], fake.Requests.Select(r => r.ProfileId).ToArray());
        Assert.Contains("ok temp", _kit.Output.Lines);
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("Freed ", StringComparison.Ordinal) && l.EndsWith(" in total.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unknown_profile_is_exit_2()
    {
        var fake = new FakeRunner(Report(CleanupRunOutcome.Completed));
        var runner = Runner(fake);

        var code = await _kit.RunAsync(runner, "--cleanup", "nope");

        Assert.Equal(CliRunner.ExitUsage, code);
        Assert.Empty(fake.Requests);
        Assert.Equal("unknown profile: nope", _kit.Output.Errors[0]);
        Assert.Contains("standard", _kit.Output.Errors[1], StringComparison.Ordinal);
        Assert.Contains("thorough", _kit.Output.Errors[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failed_run_is_exit_1()
    {
        Assert.Equal(CliRunner.ExitFailed, await _kit.RunAsync(Runner(new FakeRunner(Report(CleanupRunOutcome.Failed))), "--cleanup", "standard"));
        Assert.Equal(CliRunner.ExitFailed, await _kit.RunAsync(Runner(new FakeRunner(Report(CleanupRunOutcome.Stopped))), "--cleanup", "standard"));

        _kit.Output.Errors.Clear();
        Assert.Equal(CliRunner.ExitFailed, await _kit.RunAsync(Runner(new FakeRunner(Report(CleanupRunOutcome.Busy))), "--cleanup", "standard"));
        Assert.Equal(["another cleanup is running"], _kit.Output.Errors);
    }

    [Fact]
    public async Task A_rule_skip_prints_its_reason_and_stays_exit_0()
    {
        var fake = new FakeRunner(Report(
            CleanupRunOutcome.CompletedWithSkips, 2048, ["temp"], new CleanupNotDoneTarget("drivers", "CleanupNotDoneNotAutomatic")));

        var code = await _kit.RunAsync(Runner(fake), "--cleanup", "thorough");

        Assert.Equal(CliRunner.ExitDone, code);
        var skipped = Assert.Single(_kit.Output.Lines, l => l.StartsWith("skipped drivers: ", StringComparison.Ordinal));
        Assert.True(skipped.Length > "skipped drivers: ".Length);
        Assert.DoesNotContain("CleanupNotDoneNotAutomatic", skipped, StringComparison.Ordinal);
        Assert.Empty(_kit.Output.Errors);
    }

    [Theory]
    [InlineData("CleanupNeedsAdminSkipped")]
    [InlineData("CleanupTargetFailed")]
    [InlineData("CleanupToolFailed")]
    [InlineData("CleanupToolNotRun")]
    [InlineData("CleanupToolTimedOut")]
    [InlineData("CleanupDiskCleanupTimedOut")]
    [InlineData("CleanupStateSkipped")]
    public async Task An_area_that_did_not_finish_is_exit_1(string reasonKey)
    {
        var fake = new FakeRunner(Report(
            CleanupRunOutcome.CompletedWithSkips, 2048, ["temp"], new CleanupNotDoneTarget("winsxs", reasonKey)));

        var code = await _kit.RunAsync(Runner(fake), "--cleanup", "thorough");

        Assert.Equal(CliRunner.ExitFailed, code);
        var failed = Assert.Single(_kit.Output.Lines, l => l.StartsWith("failed winsxs: ", StringComparison.Ordinal));
        Assert.DoesNotContain(reasonKey, failed, StringComparison.Ordinal);
        Assert.Contains("ok temp", _kit.Output.Lines);
        Assert.Equal(["1 cleanup area(s) did not finish"], _kit.Output.Errors.ToArray());
    }

    [Fact]
    public async Task A_failure_beside_a_rule_skip_is_still_exit_1()
    {
        var fake = new FakeRunner(Report(
            CleanupRunOutcome.CompletedWithSkips, 0, [],
            new CleanupNotDoneTarget("drivers", "CleanupNotDoneNotAutomatic"),
            new CleanupNotDoneTarget("winsxs", "CleanupToolTimedOut")));

        Assert.Equal(CliRunner.ExitFailed, await _kit.RunAsync(Runner(fake), "--cleanup", "thorough"));
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("skipped drivers: ", StringComparison.Ordinal));
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("failed winsxs: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Request_uses_prompt_allowed_and_cli_origin()
    {
        var fake = new FakeRunner(Report(CleanupRunOutcome.NothingSelected));

        var code = await _kit.RunAsync(Runner(fake), "--cleanup", "standard");

        Assert.Equal(CliRunner.ExitDone, code);
        var request = Assert.Single(fake.Requests);
        Assert.Equal(CleanupElevationPolicy.PromptAllowed, request.Elevation);
        Assert.Equal("cli", request.Origin);
        Assert.Null(request.TargetIds);
        Assert.False(request.BackgroundPriority);
    }
}
