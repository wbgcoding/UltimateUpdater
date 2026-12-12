using System.IO;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The startup impact routes: the worker kind "autostart-impact", the service verb, the app's cache and the
/// coordinator that fills it (service, button, read-along), all against fakes.
/// </summary>
public sealed class StartupImpactTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "uu-impact-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private static StartupImpactSnapshot Snapshot(long? boot = 40_000) => new()
    {
        LastBootMs = boot,
        Items =
        [
            new() { Path = @"c:\apps\chat.exe", CpuMs = 1500, DiskBytes = 10 },
            new() { Path = @"c:\apps\sync.exe", CpuMs = 400, DiskBytes = 10 },
            new() { Path = @"c:\apps\tiny.exe", CpuMs = 5, DiskBytes = 10 },
        ],
    };

    private StartupImpactStore Store() => new(Path.Combine(_folder, "startup-impact.json"), new LoggingService());

    private static readonly DateTimeOffset Boot = new(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);

    private StartupImpactCoordinator Coordinator(StartupImpactStore? store = null, DateTimeOffset? now = null) =>
        new(store ?? Store(), new LoggingService(), () => now ?? Boot.AddHours(1), () => Boot);

    // ---- worker kind ----

    private static async Task<List<InstallProgressMessage>> RunWorker(
        JsonElement payload, Func<string, StartupImpactSnapshot?>? read, Func<string?>? appSid = null)
    {
        var buffer = new MemoryStream();
        var writer = new StreamWriter(buffer, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        StartupImpactWorker.ReadForTest.Value = read;
        StartupImpactWorker.ServerSidForTest.Value = appSid ?? (() => System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value);
        try
        {
            await StartupImpactWorker.RunJobAsync(payload, writer, "job", new LoggingService(), CancellationToken.None);
        }
        finally
        {
            StartupImpactWorker.ReadForTest.Value = null;
            StartupImpactWorker.ServerSidForTest.Value = null;
        }

        buffer.Position = 0;
        return new StreamReader(buffer).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<InstallProgressMessage>(
                JsonDocument.Parse(line).RootElement.GetProperty("payload").GetRawText(), Json)!)
            .ToList();
    }

    [Fact]
    public void The_kind_is_recognised_read_only_and_never_allowed_for_a_worker_the_service_started()
    {
        var payload = JsonSerializer.SerializeToElement(new { }, Json);
        var job = new ElevatedJob { Id = "t", Kind = StartupImpactWorker.JobKind, Exclusive = true, Payload = payload };

        Assert.True(ElevatedWorker.IsRecognizedKind(StartupImpactWorker.JobKind));
        Assert.False(ElevatedWorker.IsExclusiveJob(job));
        Assert.False(StartupWorker.IsStartupKind(StartupImpactWorker.JobKind));
        Assert.False(ViaServiceGate.Allows(StartupImpactWorker.JobKind, payload, new ServiceAdminScope { Updates = true }, out _));
    }

    [Fact]
    public async Task An_empty_payload_reads_for_the_workers_own_account_and_sends_the_snapshot()
    {
        string? askedFor = null;

        var messages = await RunWorker(JsonSerializer.SerializeToElement(new { }, Json), sid =>
        {
            askedFor = sid;
            return Snapshot();
        });

        var result = messages.Single(m => m.Type == "result");
        Assert.True(result.Success);
        Assert.Equal(3, result.StartupImpact!.Items.Count);
        Assert.Equal(40_000, result.StartupImpact.LastBootMs);
        Assert.StartsWith("S-1-", askedFor, StringComparison.Ordinal);
        Assert.Equal("done", messages[^1].Type);
    }

    [Theory]
    [InlineData("S-1-5-21-1-2-3-1001")]
    [InlineData(null)]
    public async Task A_worker_running_as_another_account_than_the_app_reads_nothing(string? appSid)
    {
        var reads = 0;

        var messages = await RunWorker(JsonSerializer.SerializeToElement(new { }, Json), _ =>
        {
            reads++;
            return Snapshot();
        }, () => appSid);

        var result = messages.Single(m => m.Type == "result");
        Assert.False(result.Success);
        Assert.Equal(StartupImpactWorker.OtherAccountDetail, result.Detail);
        Assert.Null(result.StartupImpact);
        Assert.Equal(0, reads);
    }

    [Fact]
    public void Without_an_authenticated_server_the_apps_account_is_unknown()
    {
        Assert.Null(PipePeer.ServerSid());
    }

    [Fact]
    public void The_account_of_a_process_is_read_from_its_token()
    {
        Assert.Equal(System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value, PipePeer.SidOfProcess(Environment.ProcessId));
        Assert.Null(PipePeer.SidOfProcess(0));
    }

    [Theory]
    [InlineData("""{"path":"C:\\Windows"}""")]
    [InlineData("""["a"]""")]
    [InlineData("null")]
    [InlineData("\"x\"")]
    public async Task Any_payload_but_an_empty_object_is_refused_without_a_read(string payloadJson)
    {
        var reads = 0;

        var messages = await RunWorker(JsonDocument.Parse(payloadJson).RootElement, _ =>
        {
            reads++;
            return Snapshot();
        });

        Assert.Equal(0, reads);
        var result = messages.Single(m => m.Type == "result");
        Assert.False(result.Success);
        Assert.Null(result.StartupImpact);
        Assert.Equal("done", messages[^1].Type);
    }

    [Fact]
    public async Task A_read_that_finds_nothing_is_a_failed_result_and_the_job_still_ends()
    {
        var messages = await RunWorker(JsonSerializer.SerializeToElement(new { }, Json), _ => null);

        Assert.False(messages.Single(m => m.Type == "result").Success);
        Assert.Equal("done", messages[^1].Type);
    }

    // ---- service verb ----

    private static string? Ask(Func<string, StartupImpactSnapshot?>? read, string? sid = "S-1-5-21-1-2-3-1001") =>
        ServiceControlProtocol.Respond(
            ServiceControlProtocol.BuildRequest(ServiceControlProtocol.VerbStartupImpact),
            new ServiceControlProtocol.Caller(
                new ServiceConfig(), 4711, (_, _) => throw new InvalidOperationException("must not start a worker"), sid, read));

    [Fact]
    public void The_service_verb_reads_for_the_pipe_clients_account_and_starts_nothing()
    {
        string? askedFor = null;

        var answer = ServiceControlProtocol.ParseAnswer(Ask(sid => { askedFor = sid; return Snapshot(); })!)!;

        Assert.True(answer.Ok);
        Assert.Equal("S-1-5-21-1-2-3-1001", askedFor);
        Assert.Equal(3, answer.StartupImpact!.Items.Count);
    }

    [Fact]
    public void The_service_verb_is_not_available_without_a_reader_an_account_or_a_measurement()
    {
        Assert.Equal(ServiceControlProtocol.ErrorNotAvailable, ServiceControlProtocol.ParseAnswer(Ask(null)!)!.Error);
        Assert.Equal(ServiceControlProtocol.ErrorNotAvailable, ServiceControlProtocol.ParseAnswer(Ask(_ => Snapshot(), sid: null)!)!.Error);
        Assert.Equal(ServiceControlProtocol.ErrorNotAvailable, ServiceControlProtocol.ParseAnswer(Ask(_ => null)!)!.Error);
        Assert.Equal(ServiceControlProtocol.ErrorFailed,
            ServiceControlProtocol.ParseAnswer(Ask(_ => throw new UnauthorizedAccessException())!)!.Error);
    }

    [Fact]
    public void A_full_answer_fits_the_answer_limit_and_a_request_still_stops_at_sixteen_kilobytes()
    {
        var big = new StartupImpactSnapshot
        {
            LastBootMs = 1,
            Items = [.. Enumerable.Range(0, StartupInfoParser.MaxItems)
                .Select(i => new StartupImpactItem { Path = $@"c:\program files\some vendor\some product {i}\product-{i}.exe", CpuMs = i, DiskBytes = i * 1000L })],
        };

        var line = Ask(_ => big)!;

        Assert.True(Encoding.UTF8.GetByteCount(line) > ServiceControlProtocol.MaxLineBytes);
        Assert.True(Encoding.UTF8.GetByteCount(line) < ServiceControlProtocol.MaxAnswerBytes);
        Assert.Equal(StartupInfoParser.MaxItems, ServiceControlProtocol.ParseAnswer(line)!.StartupImpact!.Items.Count);

        var longRequest = "{\"verb\":\"startup-impact\",\"jobId\":\"" + new string('x', ServiceControlProtocol.MaxLineBytes) + "\"}";
        Assert.Null(ServiceControlProtocol.Respond(longRequest, new ServiceControlProtocol.Caller(new ServiceConfig(), 1, (_, _) => throw new InvalidOperationException(), "S-1-5-21-1", _ => big)));
    }

    [Fact]
    public async Task An_answer_longer_than_the_request_limit_is_read_by_the_client_but_not_beyond_its_own_limit()
    {
        var long16 = new string('a', ServiceControlProtocol.MaxLineBytes + 100) + "\n";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(long16));
        Assert.Null(await ServiceControlProtocol.ReadLineAsync(stream, CancellationToken.None));

        stream.Position = 0;
        Assert.Equal(ServiceControlProtocol.MaxLineBytes + 100,
            (await ServiceControlProtocol.ReadLineAsync(stream, CancellationToken.None, ServiceControlProtocol.MaxAnswerBytes))!.Length);
    }

    // ---- cache ----

    [Fact]
    public void The_cache_round_trips()
    {
        var store = Store();
        var saved = new CachedStartupImpact { MeasuredUtc = Boot.AddHours(1), LastBootMs = 40_000, Items = Snapshot().Items };

        Assert.True(store.Save(saved));
        var loaded = Store().Load()!;

        Assert.Equal(saved.MeasuredUtc, loaded.MeasuredUtc);
        Assert.Equal(40_000, loaded.LastBootMs);
        Assert.Equal(3, loaded.Items.Count);
        Assert.Equal(1500, loaded.Items[0].CpuMs);
    }

    [Fact]
    public void A_cache_of_an_unknown_version_is_ignored_and_so_is_damage()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "startup-impact.json");

        File.WriteAllText(path, """{"version":2,"measuredUtc":"2026-12-09T09:00:00+00:00","items":[]}""");
        Assert.Null(Store().Load());

        File.WriteAllText(path, "{ not json");
        Assert.Null(Store().Load());

        Assert.Null(new StartupImpactStore(Path.Combine(_folder, "missing.json"), new LoggingService()).Load());
    }

    [Fact]
    public void Hostile_items_in_the_cache_are_dropped_or_clamped_on_load()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "startup-impact.json"), """
            {"version":1,"measuredUtc":"2026-12-09T09:00:00+00:00","items":[
              {"path":"relative.exe","cpuMs":5,"diskBytes":5},
              {"path":"C:\\Apps\\Ok.exe","cpuMs":-7,"diskBytes":9},
              {"path":"","cpuMs":1,"diskBytes":1}]}
            """);

        var loaded = Store().Load()!;

        var item = Assert.Single(loaded.Items);
        Assert.Equal(@"c:\apps\ok.exe", item.Path);
        Assert.Equal(0, item.CpuMs);
    }

    [Fact]
    public void A_measurement_is_needed_when_none_exists_or_it_is_older_than_the_boot()
    {
        Assert.True(StartupImpactCoordinator.NeedsMeasurementAt(null, Boot));
        Assert.True(StartupImpactCoordinator.NeedsMeasurementAt(new CachedStartupImpact { MeasuredUtc = Boot.AddMinutes(-1) }, Boot));
        Assert.False(StartupImpactCoordinator.NeedsMeasurementAt(new CachedStartupImpact { MeasuredUtc = Boot.AddMinutes(5) }, Boot));
    }

    // ---- coordinator ----

    private sealed class FakeHost(StartupImpactSnapshot? snapshot, bool running = true, bool ran = true, bool declined = false, bool serviceSession = false) : IStartupImpactHost
    {
        public int Runs { get; private set; }
        public bool IsServiceSession { get; set; } = serviceSession;
        public bool? AllowStart { get; private set; }
        public object? Payload { get; private set; }
        public bool IsRunning => running;
        public bool WasDeclined => declined;

        public Task<bool> RunAsync(object payload, Func<string, bool> onLine, bool allowStart, CancellationToken cancellationToken)
        {
            Runs++;
            AllowStart = allowStart;
            Payload = payload;
            if (ran)
            {
                if (snapshot is not null)
                {
                    var message = new InstallProgressMessage
                    {
                        Type = "result", SourceId = StartupWorker.SourceId, ItemId = "impact", Success = true, StartupImpact = snapshot,
                    };
                    onLine(JsonSerializer.Serialize(message, Json));
                }

                onLine(JsonSerializer.Serialize(new InstallProgressMessage { Type = "done" }, Json));
            }

            return Task.FromResult(ran);
        }
    }

    [Fact]
    public async Task The_button_stores_the_figures_and_the_impact_follows_the_thresholds()
    {
        var coordinator = Coordinator();
        var host = new FakeHost(Snapshot());
        var changed = 0;
        coordinator.Changed += () => changed++;

        var outcome = await coordinator.MeasureWithWorkerAsync(host, CancellationToken.None);

        Assert.Equal(StartupImpactOutcome.Measured, outcome);
        Assert.True(host.AllowStart);
        Assert.Equal("{}", JsonSerializer.Serialize(host.Payload));
        Assert.Equal(1, changed);
        Assert.Equal(StartupImpact.High, coordinator.ImpactOf(@"C:\Apps\Chat.exe"));
        Assert.Equal(StartupImpact.Medium, coordinator.ImpactOf(@"C:\Apps\Sync.exe"));
        Assert.Equal(StartupImpact.Low, coordinator.ImpactOf(@"C:\Apps\Tiny.exe"));
        Assert.Equal(StartupImpact.NotMeasured, coordinator.ImpactOf(@"C:\Apps\Unknown.exe"));
        Assert.Equal(StartupImpact.NotMeasured, coordinator.ImpactOf(null));
        Assert.Equal(Boot.AddHours(1), Store().Load()!.MeasuredUtc);
    }

    [Fact]
    public async Task A_declined_prompt_and_a_failed_read_are_told_apart_and_store_nothing()
    {
        var coordinator = Coordinator();

        Assert.Equal(StartupImpactOutcome.Declined,
            await coordinator.MeasureWithWorkerAsync(new FakeHost(null, ran: false, declined: true), CancellationToken.None));
        Assert.Equal(StartupImpactOutcome.Failed,
            await coordinator.MeasureWithWorkerAsync(new FakeHost(null, ran: false), CancellationToken.None));
        Assert.Equal(StartupImpactOutcome.Failed,
            await coordinator.MeasureWithWorkerAsync(new FakeHost(null), CancellationToken.None));
        Assert.Equal(StartupImpactOutcome.Failed,
            await coordinator.MeasureWithWorkerAsync(new FakeHost(new StartupImpactSnapshot()), CancellationToken.None));

        Assert.Null(coordinator.Cached);
        Assert.False(File.Exists(Path.Combine(_folder, "startup-impact.json")));
    }

    [Fact]
    public async Task The_service_route_fills_the_cache_without_a_host()
    {
        var coordinator = Coordinator();

        Assert.True(await coordinator.RefreshFromServiceAsync(_ => Task.FromResult<StartupImpactSnapshot?>(Snapshot()), CancellationToken.None));
        Assert.Equal(StartupImpact.High, coordinator.ImpactOf(@"C:\Apps\Chat.exe"));
        Assert.False(await coordinator.RefreshFromServiceAsync(_ => Task.FromResult<StartupImpactSnapshot?>(null), CancellationToken.None));
    }

    [Fact]
    public async Task The_read_along_runs_once_without_a_prompt_when_the_cache_is_older_than_the_boot()
    {
        var coordinator = Coordinator();
        var host = new FakeHost(Snapshot());

        await coordinator.PiggybackAsync(host, CancellationToken.None);
        await coordinator.PiggybackAsync(host, CancellationToken.None);

        Assert.Equal(1, host.Runs);
        Assert.False(host.AllowStart);
        Assert.NotNull(coordinator.Cached);
    }

    [Fact]
    public async Task The_read_along_is_skipped_when_the_cache_is_newer_than_the_boot_or_the_helper_is_not_running()
    {
        var store = Store();
        store.Save(new CachedStartupImpact { MeasuredUtc = Boot.AddMinutes(30), Items = Snapshot().Items });
        var fresh = new FakeHost(Snapshot());
        await Coordinator(store).PiggybackAsync(fresh, CancellationToken.None);
        Assert.Equal(0, fresh.Runs);

        var stale = new CachedStartupImpact { MeasuredUtc = Boot.AddMinutes(-30), Items = Snapshot().Items };
        store.Save(stale);
        var notRunning = new FakeHost(Snapshot(), running: false);
        var coordinator = Coordinator(store);
        await coordinator.PiggybackAsync(notRunning, CancellationToken.None);
        Assert.Equal(0, notRunning.Runs);

        // not running does not use up the one attempt: a later session still reads along
        var running = new FakeHost(Snapshot());
        await coordinator.PiggybackAsync(running, CancellationToken.None);
        Assert.Equal(1, running.Runs);
    }

    [Fact]
    public async Task The_read_along_skips_a_service_session_and_keeps_the_attempt_for_a_later_one()
    {
        var coordinator = Coordinator();
        var host = new FakeHost(Snapshot(), serviceSession: true);

        await coordinator.PiggybackAsync(host, CancellationToken.None);
        Assert.Equal(0, host.Runs);

        host.IsServiceSession = false;
        await coordinator.PiggybackAsync(host, CancellationToken.None);
        Assert.Equal(1, host.Runs);
    }

    [Fact]
    public async Task A_failing_read_along_is_swallowed_and_not_retried_in_the_same_run()
    {
        var coordinator = Coordinator();
        var host = new FakeHost(null, ran: false);

        await coordinator.PiggybackAsync(host, CancellationToken.None);
        await coordinator.PiggybackAsync(host, CancellationToken.None);

        Assert.Equal(1, host.Runs);
        Assert.Null(coordinator.Cached);
    }
}
