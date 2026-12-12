using System.IO;
using System.IO.Pipes;
using System.Text;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Tests;

/// <summary>
/// A worker session the service started (limited scope) can outlive the automatic run that asked for it. A job the user
/// starts afterwards must never be handed to it: the limited worker refuses what is out of scope with a bare "done".
/// </summary>
public sealed class ServiceSessionRoutingTests
{
    [Theory]
    [InlineData("uninstall-program")]
    [InlineData("uninstall-restore")]
    [InlineData("cleanup")]
    [InlineData("install")]
    public void A_user_job_never_uses_a_service_worker_or_the_service_route(string kind)
    {
        Assert.True(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: true, sessionViaService: true, serviceRouteSet: true, userInitiated: true));
        Assert.True(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: true, sessionViaService: true, serviceRouteSet: false, userInitiated: true));
        Assert.True(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: false, sessionViaService: false, serviceRouteSet: true, userInitiated: true));

        // A prompt worker or no route at all stays as it was.
        Assert.False(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: true, sessionViaService: false, serviceRouteSet: true, userInitiated: true));
        Assert.False(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: false, sessionViaService: false, serviceRouteSet: false, userInitiated: true));
    }

    [Fact]
    public void An_automatic_job_uses_a_service_worker_only_while_its_route_is_set()
    {
        Assert.False(ElevatedHost.NeedsPromptWorker("cleanup", sessionRunning: true, sessionViaService: true, serviceRouteSet: true));
        Assert.True(ElevatedHost.NeedsPromptWorker("cleanup", sessionRunning: true, sessionViaService: true, serviceRouteSet: false));
    }

    [Fact]
    public async Task An_uninstall_after_the_automatic_run_goes_to_the_prompt_host_not_to_the_lingering_service_worker()
    {
        var prompts = 0;
        await using var prompt = new ElevatedHost(new LoggingService())
        {
            StartWorkerForTest = _ => { prompts++; return null; },
        };
        var host = new ElevatedHost(new LoggingService()) { PromptHostForTest = () => prompt };
        using var workerToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var appToWorker = new MemoryStream();

        // The automatic run ended and cleared its route; the service worker stays because other work kept the session.
        host.AttachSessionForTest(
            new StreamReader(workerToApp, Encoding.UTF8),
            new StreamWriter(appToWorker, new UTF8Encoding(false)) { AutoFlush = true },
            viaService: true);
        Assert.Null(host.ServiceRoute);

        var ran = await host.RunAsync("uninstall-program", new { }, _ => false, CancellationToken.None);

        Assert.False(ran);
        Assert.Equal(1, prompts);
        Assert.Equal(0, appToWorker.Length);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task An_unattended_job_moved_off_a_lingering_service_worker_never_raises_the_prompt()
    {
        var prompts = 0;
        await using var prompt = new ElevatedHost(new LoggingService())
        {
            StartWorkerForTest = _ => { prompts++; return null; },
        };
        var host = new ElevatedHost(new LoggingService()) { PromptHostForTest = () => prompt };
        using var workerToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var appToWorker = new MemoryStream();
        host.AttachSessionForTest(
            new StreamReader(workerToApp, Encoding.UTF8),
            new StreamWriter(appToWorker, new UTF8Encoding(false)) { AutoFlush = true },
            viaService: true);
        Assert.Null(host.ServiceRoute);

        bool ran;
        using (BackgroundScope.Enter())
            ran = await host.RunAsync("install", new { }, _ => false, CancellationToken.None);

        Assert.False(ran);
        Assert.Equal(0, prompts);
        Assert.Equal(0, appToWorker.Length);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task A_user_job_in_the_same_state_may_still_raise_the_prompt()
    {
        var prompts = 0;
        await using var prompt = new ElevatedHost(new LoggingService())
        {
            StartWorkerForTest = _ => { prompts++; return null; },
        };
        var host = new ElevatedHost(new LoggingService()) { PromptHostForTest = () => prompt };
        using var workerToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var appToWorker = new MemoryStream();
        host.AttachSessionForTest(
            new StreamReader(workerToApp, Encoding.UTF8),
            new StreamWriter(appToWorker, new UTF8Encoding(false)) { AutoFlush = true },
            viaService: true);

        var ran = await host.RunAsync("install", new { }, _ => false, CancellationToken.None);

        Assert.False(ran);
        Assert.Equal(1, prompts);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task A_declined_prompt_on_the_prompt_host_is_seen_on_the_main_host_with_its_prompt_line_and_state()
    {
        await using var prompt = new ElevatedHost(new LoggingService())
        {
            StartWorkerForTest = _ => null,   // the user declines
        };
        var host = new ElevatedHost(new LoggingService()) { PromptHostForTest = () => prompt };
        using var workerToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var appToWorker = new MemoryStream();
        host.AttachSessionForTest(
            new StreamReader(workerToApp, Encoding.UTF8),
            new StreamWriter(appToWorker, new UTF8Encoding(false)) { AutoFlush = true },
            viaService: true);

        var events = new List<string>();
        host.BeforePrompt += summary => events.Add($"before:{summary.Uninstalls}");
        host.PromptEnded += () => events.Add("ended");
        Assert.False(host.WasDeclined);

        var ran = await host.RunAsync(
            "uninstall-program", new { }, _ => false, CancellationToken.None, summary: new ElevationSummary(0, 1, 0, 0));

        Assert.False(ran);
        Assert.True(host.WasDeclined);
        Assert.Equal(["before:1", "ended"], events);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task The_prompt_hosts_state_changes_reach_the_main_hosts_listeners()
    {
        await using var prompt = new ElevatedHost(new LoggingService());
        var host = new ElevatedHost(new LoggingService()) { PromptHostForTest = () => prompt };
        var states = 0;
        host.StateChanged += () => states++;
        using var workerToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var appToWorker = new MemoryStream();
        host.AttachSessionForTest(
            new StreamReader(workerToApp, Encoding.UTF8),
            new StreamWriter(appToWorker, new UTF8Encoding(false)) { AutoFlush = true },
            viaService: true);
        var afterAttach = states;

        // A user job on the lingering service session goes to the prompt host; its session flips are announced here too.
        _ = await host.RunAsync("uninstall-program", new { }, _ => false, CancellationToken.None, allowStart: false);
        prompt.SetRunningForTest(true);
        prompt.SetRunningForTest(false);

        Assert.Equal(afterAttach + 2, states);
        await host.DisposeAsync();
    }

    [Fact]
    public async Task An_automatic_job_with_its_route_set_still_uses_the_service_worker()
    {
        var host = new ElevatedHost(new LoggingService())
        {
            ServiceRoute = (_, _) => Task.FromResult<int?>(null),
            PromptHostForTest = () => throw new InvalidOperationException("the prompt host must not be used"),
        };
        using var workerToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var appToWorker = new MemoryStream();
        host.AttachSessionForTest(
            new StreamReader(workerToApp, Encoding.UTF8),
            new StreamWriter(appToWorker, new UTF8Encoding(false)) { AutoFlush = true },
            viaService: true);

        Task<bool> run;
        using (BackgroundScope.Enter())
            run = host.RunAsync("cleanup", new { }, _ => true, CancellationToken.None);

        // The job reached the service worker's pipe.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (appToWorker.Length == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.True(appToWorker.Length > 0);
        await host.DisposeAsync();
        await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5)));
    }
}
