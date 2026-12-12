using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

/// <summary>
/// The client's check of the other end of the control pipe, over injected answers: the pipe server's pid, the pid the
/// Service Control Manager reports, and the binary path it holds. No process is opened, so a standard token (which
/// Windows refuses to let open a LocalSystem process) decides exactly like an administrator.
/// </summary>
public sealed class ServiceControlGenuineTests
{
    private const string Own = @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe";

    private static Func<string?> Config(string image) => () => ServiceRegistration.BuildBinaryPath(image);

    [Fact]
    public void The_pipe_server_that_is_the_running_service_of_this_exe_is_genuine()
    {
        Assert.True(ServiceControlClient.IsGenuine(4242, () => 4242, Config(Own), Own));
    }

    [Fact]
    public void The_comparison_of_the_image_ignores_case()
    {
        Assert.True(ServiceControlClient.IsGenuine(4242, () => 4242, Config(Own.ToUpperInvariant()), Own));
    }

    [Fact]
    public void A_pipe_server_with_another_pid_than_the_service_is_refused()
    {
        Assert.False(ServiceControlClient.IsGenuine(4243, () => 4242, Config(Own), Own));
    }

    [Fact]
    public void A_service_that_is_not_running_refuses_every_pipe_server()
    {
        Assert.False(ServiceControlClient.IsGenuine(4242, () => null, Config(Own), Own));
    }

    [Fact]
    public void A_service_entry_of_another_exe_is_refused()
    {
        Assert.False(ServiceControlClient.IsGenuine(
            4242, () => 4242, Config(@"C:\Program Files\Somebody Else\other.exe"), Own));
    }

    [Fact]
    public void A_service_entry_with_other_arguments_is_refused()
    {
        Assert.False(ServiceControlClient.IsGenuine(4242, () => 4242, () => $"\"{Own}\" --something-else", Own));
    }

    [Fact]
    public void An_unreadable_service_configuration_refuses()
    {
        Assert.False(ServiceControlClient.IsGenuine(4242, () => 4242, () => null, Own));
    }

    [Fact]
    public void An_unknown_own_image_refuses()
    {
        Assert.False(ServiceControlClient.IsGenuine(4242, () => 4242, Config(Own), string.Empty));
    }
}
