using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

/// <summary>The line that says what the Windows admin prompt is for: counted per job kind, shown only when the prompt is really raised.</summary>
public class ElevationSummaryTests
{
    private static readonly Dictionary<string, string> Texts = new()
    {
        ["ElevationSummaryIntro"] = "Windows asks for admin rights for:",
        ["ElevationSummaryInstalls"] = "{0} installs",
        ["ElevationSummaryInstallsOne"] = "1 install",
        ["ElevationSummaryUninstalls"] = "{0} uninstalls",
        ["ElevationSummaryUninstallsOne"] = "1 uninstall",
        ["ElevationSummaryCleanup"] = "{0} clean up tasks",
        ["ElevationSummaryCleanupOne"] = "1 clean up task",
        ["ElevationSummaryAutostart"] = "{0} autostart changes",
        ["ElevationSummaryAutostartOne"] = "1 autostart change",
    };

    private static string Loc(string key) => Texts[key];

    [Fact]
    public void Summary_counts_job_kinds()
    {
        Assert.Equal(new ElevationSummary(3, 0, 0, 0), ElevationSummary.ForInstallBatch(3, InstallAction.Install));
        Assert.Equal(new ElevationSummary(2, 0, 0, 0), ElevationSummary.ForInstallBatch(2, InstallAction.FreshInstall));
        Assert.Equal(new ElevationSummary(0, 4, 0, 0), ElevationSummary.ForInstallBatch(4, InstallAction.Uninstall));
    }

    [Fact]
    public void Summary_text_skips_zero_parts()
    {
        Assert.Equal("Windows asks for admin rights for: 3 installs, 1 uninstall",
            new ElevationSummary(3, 1, 0, 0).LineText(Loc));
        Assert.Equal("Windows asks for admin rights for: 1 clean up task, 2 autostart changes",
            new ElevationSummary(0, 0, 1, 2).LineText(Loc));
        Assert.Equal("1 install", new ElevationSummary(1, 0, 0, 0).PartsText(Loc));
        Assert.Equal(string.Empty, new ElevationSummary(0, 0, 0, 0).LineText(Loc));
        Assert.True(new ElevationSummary(0, 0, 0, 0).IsEmpty);
    }

    [Fact]
    public async Task The_line_goes_up_before_the_prompt_and_comes_down_after_it()
    {
        var host = new ElevatedHost(new LoggingService());
        var events = new List<string>();
        host.BeforePrompt += summary => events.Add($"before:{summary.Installs}");
        host.PromptEnded += () => events.Add("ended");
        host.StartWorkerForTest = _ =>
        {
            events.Add("prompt");
            return null;   // the user declined
        };

        var started = await host.EnsureStartedAsync(CancellationToken.None, summary: new ElevationSummary(3, 0, 0, 0));

        Assert.False(started);
        Assert.True(host.WasDeclined);
        Assert.Equal(["before:3", "prompt", "ended"], events);
    }

    [Fact]
    public async Task No_summary_when_the_worker_already_runs()
    {
        var host = new ElevatedHost(new LoggingService());
        var raised = 0;
        host.BeforePrompt += _ => raised++;
        host.StartWorkerForTest = _ => throw new InvalidOperationException("no second prompt");
        host.SetRunningForTest(true);

        var started = await host.EnsureStartedAsync(CancellationToken.None, summary: new ElevationSummary(1, 0, 0, 0));

        Assert.True(started);
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task No_line_when_the_caller_passes_no_summary()
    {
        var host = new ElevatedHost(new LoggingService());
        var raised = 0;
        var ended = 0;
        host.BeforePrompt += _ => raised++;
        host.PromptEnded += () => ended++;
        host.StartWorkerForTest = _ => null;

        await host.EnsureStartedAsync(CancellationToken.None);
        await host.EnsureStartedAsync(CancellationToken.None, force: true, summary: new ElevationSummary(0, 0, 0, 0));

        Assert.Equal(0, raised);
        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task A_listener_that_throws_does_not_stop_the_start()
    {
        var host = new ElevatedHost(new LoggingService());
        host.BeforePrompt += _ => throw new InvalidOperationException("a listener bug");
        host.StartWorkerForTest = _ => null;

        var started = await host.EnsureStartedAsync(CancellationToken.None, summary: new ElevationSummary(1, 0, 0, 0));

        Assert.False(started);
    }
}
