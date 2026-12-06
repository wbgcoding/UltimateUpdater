using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Tests;

public class ServiceArgumentTests
{
    [Fact]
    public void A_start_without_the_switch_is_an_ordinary_start()
    {
        Assert.Equal(ServiceStartDecision.NotService, ServiceArguments.Decide([], userInteractive: true, isSystem: false));
        Assert.Equal(ServiceStartDecision.NotService, ServiceArguments.Decide(["--tray"], userInteractive: true, isSystem: false));
        Assert.Equal(ServiceStartDecision.NotService, ServiceArguments.Decide(["--background", "scan"], userInteractive: false, isSystem: true));
    }

    [Fact]
    public void The_switch_alone_from_a_non_interactive_system_process_runs_the_service()
    {
        Assert.Equal(ServiceStartDecision.Run, ServiceArguments.Decide(["--service"], userInteractive: false, isSystem: true));
    }

    [Theory]
    [InlineData("--service", "--tray")]
    [InlineData("--tray", "--service")]
    [InlineData("--service", "extra")]
    [InlineData("--service", "--service")]
    public void The_switch_with_any_other_argument_is_refused(params string[] args)
    {
        Assert.Equal(ServiceStartDecision.Refuse, ServiceArguments.Decide(args, userInteractive: false, isSystem: true));
    }

    [Fact]
    public void An_interactive_process_is_refused_even_as_system()
    {
        Assert.Equal(ServiceStartDecision.Refuse, ServiceArguments.Decide(["--service"], userInteractive: true, isSystem: true));
    }

    [Fact]
    public void Any_other_account_is_refused()
    {
        Assert.Equal(ServiceStartDecision.Refuse, ServiceArguments.Decide(["--service"], userInteractive: false, isSystem: false));
    }

    [Theory]
    [InlineData("--SERVICE")]
    [InlineData("--Service")]
    public void A_differently_cased_switch_is_refused_rather_than_run(string spelling)
    {
        Assert.Equal(ServiceStartDecision.Refuse, ServiceArguments.Decide([spelling], userInteractive: false, isSystem: true));
    }

    [Fact]
    public void The_switch_is_never_a_worker_mode()
    {
        Assert.False(ElevationService.IsWorkerInvocation(["--service"]));
        Assert.True(ServiceArguments.IsRequested(["--tray", "--service"]));
        Assert.False(ServiceArguments.IsRequested(["--elevated-worker"]));
    }
}
