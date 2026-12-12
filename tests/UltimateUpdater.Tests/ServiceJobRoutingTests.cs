using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Tests;

/// <summary>
/// A job that sets up, removes or re-configures the service must run in a worker the consent prompt started: the
/// worker the service starts refuses every service-* kind, and the service never changes itself through its own worker.
/// </summary>
public sealed class ServiceJobRoutingTests
{
    [Theory]
    [InlineData("service-install")]
    [InlineData("service-remove")]
    [InlineData("service-config")]
    public void A_service_job_never_uses_a_worker_the_service_started(string kind)
    {
        // A service worker is live: bypass it.
        Assert.True(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: true, sessionViaService: true, serviceRouteSet: false));
        Assert.True(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: true, sessionViaService: true, serviceRouteSet: true));

        // Nothing runs and the next start would go through the service: bypass the route.
        Assert.True(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: false, sessionViaService: false, serviceRouteSet: true));
    }

    [Theory]
    [InlineData("service-install")]
    [InlineData("service-remove")]
    [InlineData("service-config")]
    public void A_service_job_reuses_a_running_prompt_worker_and_starts_one_when_no_route_is_set(string kind)
    {
        Assert.False(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: true, sessionViaService: false, serviceRouteSet: true));
        Assert.False(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: false, sessionViaService: false, serviceRouteSet: false));
    }

    [Theory]
    [InlineData("install")]
    [InlineData("cleanup")]
    [InlineData("cleanup-registry")]
    public void Any_other_job_keeps_the_route_it_has(string kind)
    {
        Assert.False(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: true, sessionViaService: true, serviceRouteSet: true));
        Assert.False(ElevatedHost.NeedsPromptWorker(kind, sessionRunning: false, sessionViaService: false, serviceRouteSet: true));
    }

    [Fact]
    public async Task A_service_job_with_a_service_route_set_goes_to_the_prompt_host_and_never_asks_the_service()
    {
        var routeCalls = 0;
        await using var prompt = new ElevatedHost(new LoggingService()) { EnsureStartedOverrideForTest = _ => Task.FromResult(false) };
        await using var shared = new ElevatedHost(new LoggingService())
        {
            ServiceRoute = (_, _) => { routeCalls++; return Task.FromResult<int?>(null); },
            PromptHostForTest = () => prompt,
        };

        var ran = await shared.RunAsync("service-remove", new { }, _ => false, CancellationToken.None);

        Assert.False(ran);
        Assert.Equal(0, routeCalls);
        Assert.False(prompt.IsRunning);
    }

    [Fact]
    public async Task Another_job_with_a_service_route_set_still_asks_the_service()
    {
        var routeCalls = 0;
        await using var shared = new ElevatedHost(new LoggingService())
        {
            ServiceRoute = (_, _) => { routeCalls++; return Task.FromResult<int?>(null); },
        };

        // Inside an automatic run (background scope): that job keeps the service route.
        bool ran;
        using (BackgroundScope.Enter())
            ran = await shared.RunAsync("cleanup", new { }, _ => false, CancellationToken.None);

        Assert.False(ran);
        Assert.Equal(1, routeCalls);
    }

    [Fact]
    public async Task Letting_go_of_the_own_session_keeps_the_prompt_host_and_shutdown_ends_it()
    {
        await using var prompt = new ElevatedHost(new LoggingService()) { EnsureStartedOverrideForTest = _ => Task.FromResult(false) };
        prompt.SetRunningForTest(true);
        var shared = new ElevatedHost(new LoggingService())
        {
            ServiceRoute = (_, _) => Task.FromResult<int?>(null),
            PromptHostForTest = () => prompt,
        };
        await shared.RunAsync("service-config", new { }, _ => false, CancellationToken.None);

        await shared.EndSessionAsync();
        Assert.True(prompt.IsRunning);

        await shared.DisposeAsync();
        Assert.False(prompt.IsRunning);
    }

    [Fact]
    public async Task A_service_job_during_an_unattended_run_never_raises_the_consent_prompt()
    {
        var prompts = 0;
        await using var prompt = new ElevatedHost(new LoggingService())
        {
            StartWorkerForTest = _ => { prompts++; return null; },
        };
        await using var shared = new ElevatedHost(new LoggingService())
        {
            ServiceRoute = (_, _) => Task.FromResult<int?>(null),
            PromptHostForTest = () => prompt,
        };

        // The unattended run marks its work as background; only that kind of job is refused a prompt.
        using (BackgroundScope.Enter())
            Assert.False(await shared.RunAsync("service-remove", new { }, _ => false, CancellationToken.None));

        Assert.Equal(0, prompts);
    }

    [Fact]
    public async Task A_service_job_the_user_starts_raises_the_prompt_even_while_a_route_lingers_from_an_automatic_run()
    {
        var prompts = 0;
        await using var prompt = new ElevatedHost(new LoggingService())
        {
            StartWorkerForTest = _ => { prompts++; return null; },
        };
        await using var shared = new ElevatedHost(new LoggingService())
        {
            ServiceRoute = (_, _) => Task.FromResult<int?>(null),
            PromptHostForTest = () => prompt,
        };

        Assert.False(await shared.RunAsync("service-remove", new { }, _ => false, CancellationToken.None));
        Assert.Equal(1, prompts);
    }

    [Fact]
    public async Task A_service_job_without_a_route_may_raise_the_consent_prompt()
    {
        var prompts = 0;
        await using var shared = new ElevatedHost(new LoggingService())
        {
            StartWorkerForTest = _ => { prompts++; return null; },
        };

        Assert.False(await shared.RunAsync("service-remove", new { }, _ => false, CancellationToken.None));
        Assert.Equal(1, prompts);
    }
}
