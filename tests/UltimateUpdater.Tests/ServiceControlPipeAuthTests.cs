using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Processes;

namespace UltimateUpdater.Tests;

/// <summary>
/// The real control pipe with an in-process server: who it answers and whose answers the client believes. The service's
/// own image is injected, so no service has to run.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class ServiceControlPipeAuthTests
{
    private static readonly string OwnImage = ProcessImage.TryGetPath(Environment.ProcessId)!;
    private static readonly LoggingService Logging = new(_ => { });

    private sealed class Probe
    {
        public int ConfigLookups;
        public int Starts;
    }

    private static string NewPipeName() => "UltimateUpdater.Service.test-" + Guid.NewGuid().ToString("N");

    private static PipeSecurity CurrentUserOnly()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private static ServiceControlServer Server(string pipe, string expectedImage, Probe probe)
    {
        var hooks = new ServiceControlServer.Hooks(
            expectedImage,
            ProcessImage.TryGetPath,
            _ =>
            {
                Interlocked.Increment(ref probe.ConfigLookups);
                var config = new ServiceConfig { Jobs = [new ServiceJob { JobId = "update", Mode = UltimateUpdater.Models.Settings.AutomationMode.Automatic }] };
                config.AdminScope.Updates = true;
                return config;
            },
            _ => 1u,
            (_, _) => true,
            (_, _, _, _) =>
            {
                Interlocked.Increment(ref probe.Starts);
                return new LaunchResult(777, NotStarted.None);
            });
        return new ServiceControlServer(hooks, ServiceLog.Silent, pipe, CurrentUserOnly());
    }

    /// <summary>The service entry the SCM holds always runs <see cref="OwnImage"/> here (the in-process server).</summary>
    private static ServiceControlClient Client(string pipe, int servicePid, string ownImage) =>
        new(() => servicePid, () => ServiceRegistration.BuildBinaryPath(OwnImage), ownImage, Logging, pipe);

    [Fact]
    public async Task A_client_that_is_this_program_gets_its_answers_from_a_service_that_is_this_program()
    {
        var pipe = NewPipeName();
        var probe = new Probe();
        using var server = Server(pipe, OwnImage, probe);
        Assert.True(server.TryStart());
        var client = Client(pipe, Environment.ProcessId, OwnImage);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        Assert.False(string.IsNullOrEmpty(await client.PingAsync(cancel.Token)));
        Assert.Equal(777, await client.StartWorkerAsync("UltimateUpdater-elevated-0123456789abcdef0123456789abcdef", "update", cancel.Token));
        Assert.Equal(1, probe.Starts);
    }

    [Fact]
    public async Task A_client_with_another_image_gets_no_answer()
    {
        var pipe = NewPipeName();
        var probe = new Probe();
        using var server = Server(pipe, @"C:\Program Files\Somebody Else\other.exe", probe);
        Assert.True(server.TryStart());
        var client = Client(pipe, Environment.ProcessId, OwnImage);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        Assert.Null(await client.PingAsync(cancel.Token));
        Assert.Null(await client.StartWorkerAsync("UltimateUpdater-elevated-0123456789abcdef0123456789abcdef", "update", cancel.Token));
        Assert.Equal(0, probe.Starts);
        Assert.Equal(0, probe.ConfigLookups);
    }

    [Fact]
    public async Task A_client_served_by_a_process_with_another_pid_refuses_the_server_and_sends_nothing()
    {
        var pipe = NewPipeName();
        var probe = new Probe();
        using var server = Server(pipe, OwnImage, probe);
        Assert.True(server.TryStart());
        var client = Client(pipe, Environment.ProcessId + 1, OwnImage);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        Assert.Null(await client.PingAsync(cancel.Token));
        Assert.Equal(0, probe.ConfigLookups);
    }

    [Fact]
    public async Task A_client_whose_server_runs_another_image_refuses_the_server()
    {
        var pipe = NewPipeName();
        var probe = new Probe();
        using var server = Server(pipe, OwnImage, probe);
        Assert.True(server.TryStart());
        var client = Client(pipe, Environment.ProcessId, @"C:\Program Files\Somebody Else\other.exe");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        Assert.Null(await client.PingAsync(cancel.Token));
        Assert.Equal(0, probe.ConfigLookups);
    }

    [Fact]
    public void A_name_that_is_already_served_stops_the_second_server()
    {
        var pipe = NewPipeName();
        using var first = Server(pipe, OwnImage, new Probe());
        using var second = Server(pipe, OwnImage, new Probe());

        Assert.True(first.TryStart());
        Assert.False(second.TryStart());
    }
}
