using System.Text.Json;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

/// <summary>The service's control vocabulary and the limits of a worker it started, decided without Windows or a pipe.</summary>
public sealed class ServiceControlProtocolTests
{
    private const string GoodPipe = "UltimateUpdater-elevated-0123456789abcdef0123456789abcdef";

    private static ServiceConfig Config(string jobId = "update", AutomationMode mode = AutomationMode.Automatic, bool updates = true, params string[] rows)
    {
        var config = new ServiceConfig { Jobs = [new ServiceJob { JobId = jobId, Mode = mode }] };
        config.AdminScope.Updates = updates;
        config.AdminScope.CleanupRowIds = [.. rows];
        return config;
    }

    private sealed class Starter(LaunchResult result)
    {
        public List<(string Pipe, int ClientPid)> Calls { get; } = [];

        public LaunchResult Start(string pipe, int clientPid)
        {
            Calls.Add((pipe, clientPid));
            return result;
        }
    }

    private static string? Ask(string line, ServiceConfig config, Starter starter, int clientPid = 4711) =>
        ServiceControlProtocol.Respond(line, new ServiceControlProtocol.Caller(config, clientPid, starter.Start));

    private static string StartRequest(string pipe = GoodPipe, string job = "update") =>
        ServiceControlProtocol.BuildRequest(ServiceControlProtocol.VerbStartWorker, pipe, job);

    private static string ErrorOf(string? answer) => ServiceControlProtocol.ParseAnswer(answer!)?.Error ?? "(none)";

    [Fact]
    public void Ping_answers_the_version_and_starts_nothing()
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        var answer = ServiceControlProtocol.ParseAnswer(Ask("""{"verb":"ping"}""", Config(), starter)!);

        Assert.True(answer?.Ok);
        Assert.False(string.IsNullOrEmpty(answer?.Version));
        Assert.Empty(starter.Calls);
    }

    [Theory]
    [InlineData("""{"verb":"format-disk"}""")]
    [InlineData("""{"verb":"PING"}""")]
    [InlineData("""{"verb":""}""")]
    public void An_unknown_verb_is_refused_and_starts_nothing(string line)
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        Assert.Equal(ServiceControlProtocol.ErrorRefused, ErrorOf(Ask(line, Config(), starter)));
        Assert.Empty(starter.Calls);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"verb":"ping","clientPid":1}""")]
    [InlineData("""{"verb":"start-worker","pipeName":"x","jobId":"update","clientPid":4}""")]
    public void A_line_that_is_not_a_request_gets_no_answer(string line)
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        Assert.Null(Ask(line, Config(), starter));
        Assert.Empty(starter.Calls);
    }

    [Fact]
    public void An_oversized_line_gets_no_answer()
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));
        var line = """{"verb":"ping","pipeName":"%PAD%"}""".Replace("%PAD%", new string('a', ServiceControlProtocol.MaxLineBytes));

        Assert.Null(Ask(line, Config(), starter));
        Assert.Empty(starter.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("UltimateUpdater-elevated-0123")]
    [InlineData("UltimateUpdater-elevated-0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("UltimateUpdater-elevated-0123456789abcdef0123456789abcdef\n")]
    [InlineData("..\\evil-0123456789abcdef0123456789abcdef")]
    [InlineData("UltimateUpdater-elevated-0123456789abcdef0123456789abcdef --x")]
    public void A_bad_pipe_name_is_refused_and_starts_nothing(string pipe)
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        Assert.Equal(ServiceControlProtocol.ErrorRefused, ErrorOf(Ask(StartRequest(pipe), Config(), starter)));
        Assert.Empty(starter.Calls);
    }

    [Fact]
    public void A_job_that_is_not_in_the_config_is_refused()
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        Assert.Equal(ServiceControlProtocol.ErrorRefused, ErrorOf(Ask(StartRequest(job: "cleanup-weekly"), Config(), starter)));
        Assert.Empty(starter.Calls);
    }

    [Fact]
    public void A_job_in_Ask_mode_is_refused()
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        Assert.Equal(ServiceControlProtocol.ErrorRefused, ErrorOf(Ask(StartRequest(), Config(mode: AutomationMode.Ask), starter)));
        Assert.Empty(starter.Calls);
    }

    [Theory]
    [InlineData("scan")]
    [InlineData("startup-guard")]
    public void The_scan_and_the_startup_guard_never_get_administrator_rights(string job)
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        Assert.Equal(ServiceControlProtocol.ErrorRefused, ErrorOf(Ask(StartRequest(job: job), Config(job, AutomationMode.Automatic, true, "x"), starter)));
        Assert.Empty(starter.Calls);
    }

    [Fact]
    public void An_update_job_needs_the_update_scope()
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        Assert.Equal(ServiceControlProtocol.ErrorRefused, ErrorOf(Ask(StartRequest(), Config(updates: false), starter)));
        Assert.Empty(starter.Calls);
    }

    [Fact]
    public void An_automatic_job_inside_the_scope_starts_the_worker_with_the_pid_from_the_pipe()
    {
        var starter = new Starter(new LaunchResult(9001, NotStarted.None));

        var answer = ServiceControlProtocol.ParseAnswer(Ask(StartRequest(), Config(), starter, clientPid: 4711)!);

        Assert.True(answer?.Ok);
        Assert.Equal(9001, answer?.Pid);
        Assert.Equal((GoodPipe, 4711), Assert.Single(starter.Calls));
    }

    [Fact]
    public void A_cleanup_plan_needs_at_least_one_allowed_row()
    {
        var starter = new Starter(new LaunchResult(7, NotStarted.None));

        Assert.Equal(ServiceControlProtocol.ErrorRefused, ErrorOf(Ask(StartRequest(job: "cleanup-weekly"), Config("cleanup-weekly"), starter)));
        Assert.True(ServiceControlProtocol.ParseAnswer(Ask(StartRequest(job: "cleanup-weekly"), Config("cleanup-weekly", AutomationMode.Automatic, true, "windows-update"), starter)!)?.Ok);
    }

    [Theory]
    [InlineData("NoAdmin", "no-admin")]
    [InlineData("UnsafeEnvironment", "unsafe-environment")]
    [InlineData("NoSession", "no-session")]
    [InlineData("UntrustedImage", "failed")]
    [InlineData("Failed", "failed")]
    public void A_start_that_did_not_happen_is_answered_with_its_reason(string reason, string code)
    {
        var starter = new Starter(LaunchResult.Refused(Enum.Parse<NotStarted>(reason)));

        Assert.Equal(code, ErrorOf(Ask(StartRequest(), Config(), starter)));
    }

    [Fact]
    public void The_startup_impact_verb_is_not_available_without_a_reader()
    {
        var starter = new Starter(new LaunchResult(1, NotStarted.None));

        Assert.Equal(ServiceControlProtocol.ErrorNotAvailable, ErrorOf(Ask("""{"verb":"startup-impact"}""", Config(), starter)));
        Assert.Empty(starter.Calls);
    }

    [Theory]
    [InlineData("PATH=C:\\Windows", 0)]
    [InlineData("DOTNET_STARTUP_HOOKS=C:\\x.dll", 1)]
    [InlineData("CORECLR_PROFILER=x", 1)]
    [InlineData("CORECLR_ENABLE_PROFILING=1", 1)]
    public void An_environment_with_a_runtime_load_name_is_unsafe(string entry, int blocked)
    {
        Assert.Equal(blocked, EnvironmentNames.Blocked(["TEMP=C:\\t", entry]).Count);
    }

    [Fact]
    public void An_unsafe_environment_ends_in_the_unsafe_environment_answer()
    {
        // The launcher turns a block with a load name into this refusal; the protocol must pass it on by name.
        var refused = EnvironmentNames.Blocked(["DOTNET_STARTUP_HOOKS=C:\\x.dll"]).Count > 0
            ? LaunchResult.Refused(NotStarted.UnsafeEnvironment)
            : new LaunchResult(5, NotStarted.None);

        Assert.Equal("unsafe-environment", ErrorOf(Ask(StartRequest(), Config(), new Starter(refused))));
    }

    private static JsonElement Payload(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static ServiceAdminScope Scope(bool updates, params string[] rows) =>
        new() { Updates = updates, CleanupRowIds = [.. rows] };

    [Theory]
    [InlineData("service-register")]
    [InlineData("service-config")]
    [InlineData("service-anything")]
    [InlineData("uninstall-program")]
    [InlineData("uninstall-restore")]
    [InlineData("cleanup-custom-task")]
    [InlineData("cleanup-hibernation")]
    [InlineData("something-new")]
    public void A_worker_started_by_the_service_refuses_every_other_kind(string kind)
    {
        Assert.False(ViaServiceGate.Allows(kind, Payload("{}"), Scope(true, "a"), out var reason));
        Assert.False(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void A_worker_started_by_the_service_installs_only_with_the_update_scope()
    {
        Assert.True(ViaServiceGate.Allows("install", Payload("{}"), Scope(true), out _));
        Assert.False(ViaServiceGate.Allows("install", Payload("{}"), Scope(false), out _));
    }

    [Theory]
    [InlineData("""{"command":"clean","targetIds":["a"]}""", true)]
    [InlineData("""{"command":"scan","targetIds":["a","b"]}""", true)]
    [InlineData("""{"command":"clean","targetIds":["a","c"]}""", false)]
    [InlineData("""{"command":"clean","targetIds":["c"]}""", false)]
    [InlineData("""{"command":"clean","targetIds":[]}""", false)]
    [InlineData("""{"command":"clean"}""", false)]
    [InlineData("""{"command":"leftovers","targetIds":["a"]}""", false)]
    [InlineData("""{"command":"analyze","targetIds":["a"]}""", false)]
    [InlineData("""{"command":"clean","targetIds":[1]}""", false)]
    [InlineData("""{"targetIds":["a"]}""", false)]
    [InlineData("[]", false)]
    public void A_worker_started_by_the_service_cleans_only_rows_inside_its_scope(string payload, bool allowed)
    {
        foreach (var kind in new[] { "cleanup", "cleanup-repair", "cleanup-diskcleanup", "cleanup-defrag", "cleanup-registry" })
            Assert.Equal(allowed, ViaServiceGate.Allows(kind, Payload(payload), Scope(false, "a", "b"), out _, () => new HashSet<string> { "a", "b" }));
    }
}
