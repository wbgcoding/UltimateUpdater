using System.Text;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The "autostart-change" job inside the elevated worker, against a fake system: what it refuses, what it applies,
/// and that one bad item refuses the whole job. Nothing real is read or changed.
/// </summary>
public class StartupWorkerTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed class FakeSystem : IStartupSystem, IStartupServiceControl, IStartupTaskControl
    {
        public HashSet<string> RunValues { get; } = new(StringComparer.OrdinalIgnoreCase) { "Tool" };
        public HashSet<string> FolderFiles { get; } = new(StringComparer.OrdinalIgnoreCase) { "Chat.lnk" };
        public Dictionary<string, int> Types { get; } = new(StringComparer.OrdinalIgnoreCase) { ["Spooler"] = 0x10, ["Tcpip"] = 0x1 };
        public HashSet<string> TasksPresent { get; } = new(StringComparer.OrdinalIgnoreCase)
            { @"\Vendor\Updater", @"\Microsoft\Windows\Defrag\Scheduled", @"\UltimateUpdater Scan S-1-5-21-1-2-3-1001", @"\Vendor\UltimateUpdater Sync" };
        public Dictionary<string, string[]> Dependents { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Calls { get; } = [];
        public Exception? Throw { get; set; }

        public IStartupServiceControl Services => this;
        public IStartupTaskControl Tasks => this;

        public bool RunValueExists(string approvalKey, string name) => RunValues.Contains(name);
        public bool CommonStartupFileExists(string name) => FolderFiles.Contains(name);
        public int? ServiceType(string name) => Types.TryGetValue(name, out var t) ? t : null;

        public void WriteApproved(string approvalKey, string name, bool enabled) => Record($"approved {approvalKey} {name}={enabled}");
        public void SetStartType(string name, StartupServiceStartType startType) => Record($"starttype {name}={startType}");
        public void Start(string name) => Record($"start {name}");
        public void Stop(string name) => Record($"stop {name}");
        public Dictionary<string, string[]> DependentsAfterFirstRead { get; } = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dependentsRead = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<string> RunningDependents(string name)
        {
            // A second read of the same service sees what started in the meantime, when a test says so.
            if (!_dependentsRead.Add(name) && DependentsAfterFirstRead.TryGetValue(name, out var later))
                return later;

            return Dependents.TryGetValue(name, out var d) ? d : [];
        }

        public bool Exists(string taskPath) => TasksPresent.Contains(taskPath);
        public void SetEnabled(string taskPath, bool enabled) => Record($"task {taskPath}={enabled}");
        public void Run(string taskPath) => Record($"run {taskPath}");
        public void Delete(string taskPath) => Record($"delete {taskPath}");

        private void Record(string call)
        {
            if (Throw is not null)
                throw Throw;
            Calls.Add(call);
        }
    }

    private static StartupChangeRequest Approved(string name = "Tool", string key = "Run", string hive = "HKLM") => new()
    {
        Action = StartupChangeRequest.ApprovedSet, Hive = hive, Subkey = StartupWorker.ApprovedPrefix + key, Name = name, Enabled = false,
    };

    private static async Task<List<InstallProgressMessage>> Run(FakeSystem system, params object[] items) =>
        await RunPayload(system, JsonSerializer.SerializeToElement(items, Json));

    private static async Task<List<InstallProgressMessage>> RunPayload(FakeSystem system, JsonElement payload)
    {
        var buffer = new MemoryStream();
        var writer = new StreamWriter(buffer, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        StartupWorker.SystemForTest.Value = system;
        try
        {
            await StartupWorker.RunChangeJobAsync(payload, writer, "job", new LoggingService(), CancellationToken.None);
        }
        finally
        {
            StartupWorker.SystemForTest.Value = null;
        }

        buffer.Position = 0;
        var lines = new StreamReader(buffer).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return lines.Select(line =>
            JsonSerializer.Deserialize<InstallProgressMessage>(JsonDocument.Parse(line).RootElement.GetProperty("payload").GetRawText(), Json)!).ToList();
    }

    private static string[] Details(List<InstallProgressMessage> messages) =>
        messages.Where(m => m.Type == "result").Select(m => m.Detail ?? "ok").ToArray();

    [Fact]
    public async Task A_valid_switch_is_applied_and_answered_per_item()
    {
        var system = new FakeSystem();

        var messages = await Run(system, Approved(), Approved("Chat.lnk", "StartupFolder"));

        Assert.Equal(["approved Run Tool=False", "approved StartupFolder Chat.lnk=False"], system.Calls);
        Assert.All(messages.Where(m => m.Type == "result"), m => Assert.True(m.Success));
        Assert.Equal("done", messages[^1].Type);
    }

    [Theory]
    [InlineData("HKCU", "Run", "hive")]
    [InlineData("HKLM", "Other", "subkey")]
    public async Task A_switch_outside_the_machine_approval_keys_is_refused(string hive, string key, string reason)
    {
        var system = new FakeSystem();

        var messages = await Run(system, Approved(hive: hive, key: key));

        Assert.Equal([reason], Details(messages));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_switch_for_an_entry_that_does_not_exist_is_refused()
    {
        var system = new FakeSystem();

        Assert.Equal(["no-such-entry"], Details(await Run(system, Approved("Nope"))));
        Assert.Equal(["name"], Details(await Run(system, Approved(@"..\Tool"))));
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData("RpcSs", "service-critical")]
    [InlineData("Tcpip", "service-type")]
    [InlineData("UltimateUpdaterService", "service-own")]
    [InlineData("Missing", "no-such-service")]
    [InlineData(@"..\Spooler", "service-name")]
    public async Task A_critical_own_unknown_or_oddly_named_service_is_refused(string name, string reason)
    {
        var system = new FakeSystem();
        system.Types["RpcSs"] = 0x20;
        system.Types["UltimateUpdaterService"] = 0x10;

        var request = new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = name, StartType = "Disabled" };

        Assert.Equal([reason], Details(await Run(system, request)));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_driver_is_refused_even_when_it_is_not_on_the_critical_list()
    {
        var system = new FakeSystem();
        system.Types["VendorDriver"] = 0x1;

        var request = new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = "VendorDriver", StartType = "Disabled" };

        Assert.Equal(["service-type"], Details(await Run(system, request)));
    }

    [Fact]
    public async Task A_start_type_that_is_not_one_of_the_four_is_refused()
    {
        var system = new FakeSystem();

        foreach (var bad in new[] { "Boot", "System", "4", "disabled ", "" })
        {
            var request = new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = "Spooler", StartType = bad };
            Assert.Equal(["start-type"], Details(await Run(system, request)));
        }

        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_service_is_switched_started_and_stopped_with_its_listed_dependents_first()
    {
        var system = new FakeSystem();
        system.Dependents["Spooler"] = ["Fax"];

        var messages = await Run(system,
            new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = "Spooler", StartType = "Manual" },
            new StartupChangeRequest { Action = StartupChangeRequest.ServiceStart, Name = "Spooler" },
            new StartupChangeRequest { Action = StartupChangeRequest.ServiceStop, Name = "Spooler", Dependents = ["Fax"] });

        Assert.Equal(["starttype Spooler=Manual", "start Spooler", "stop Fax", "stop Spooler"], system.Calls);
        Assert.All(messages.Where(m => m.Type == "result"), m => Assert.True(m.Success));
    }

    [Fact]
    public async Task A_stop_with_a_running_dependent_the_payload_did_not_list_is_refused()
    {
        var system = new FakeSystem();
        system.Dependents["Spooler"] = ["Fax"];

        var request = new StartupChangeRequest { Action = StartupChangeRequest.ServiceStop, Name = "Spooler", Dependents = [] };

        Assert.Equal(["dependent-not-listed"], Details(await Run(system, request)));
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData("Fax")]
    [InlineData("RpcSs")]
    [InlineData("UltimateUpdaterService")]
    public async Task A_dependent_that_started_after_the_validation_is_never_stopped(string started)
    {
        var system = new FakeSystem();
        system.Dependents["Spooler"] = ["Print"];
        system.DependentsAfterFirstRead["Spooler"] = ["Print", started];

        var request = new StartupChangeRequest { Action = StartupChangeRequest.ServiceStop, Name = "Spooler", Dependents = ["Print"] };

        var messages = await Run(system, request);

        Assert.False(messages.Single(m => m.Type == "result").Success);
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData("RpcSs")]
    [InlineData("UltimateUpdaterService")]
    public async Task A_stop_never_takes_a_critical_or_own_dependent_down_even_when_it_is_listed(string dependent)
    {
        var system = new FakeSystem();
        system.Dependents["Spooler"] = [dependent];

        var request = new StartupChangeRequest { Action = StartupChangeRequest.ServiceStop, Name = "Spooler", Dependents = [dependent] };

        Assert.Equal(["dependent-critical"], Details(await Run(system, request)));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_task_is_enabled_or_run_but_never_the_apps_own_and_a_microsoft_task_only_switches()
    {
        var system = new FakeSystem();

        Assert.Equal(["ok"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskEnabled, Path = @"\Vendor\Updater", Enabled = false })));
        Assert.Equal(["ok"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskRun, Path = @"\Vendor\Updater" })));
        Assert.Equal(["ok"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskEnabled, Path = @"\Microsoft\Windows\Defrag\Scheduled", Enabled = false })));
        Assert.Equal(@"task \Vendor\Updater=False|run \Vendor\Updater|task \Microsoft\Windows\Defrag\Scheduled=False", string.Join('|', system.Calls));

        system.Calls.Clear();
        Assert.Equal(["task-microsoft"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskDelete, Path = @"\Microsoft\Windows\Defrag\Scheduled" })));
        Assert.Equal(["task-microsoft"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskRun, Path = @"\Microsoft\Windows\Defrag\Scheduled" })));
        Assert.Equal(["task-own"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskEnabled, Path = @"\UltimateUpdater Scan S-1-5-21-1-2-3-1001", Enabled = false })));
        Assert.Equal(["task-path"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskRun, Path = @"C:\evil.exe" })));
        Assert.Equal(["no-such-task"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskRun, Path = @"\Vendor\Missing" })));
        Assert.Empty(system.Calls);

        // A foreign task that only borrows the name is an ordinary entry, not the app's own.
        Assert.Equal(["ok"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskEnabled, Path = @"\Vendor\UltimateUpdater Sync", Enabled = false })));
        Assert.Equal(@"task \Vendor\UltimateUpdater Sync=False", string.Join('|', system.Calls));
    }

    [Theory]
    [InlineData(@"\Microsoft\Windows\Windows Defender\Windows Defender Scheduled Scan")]
    [InlineData(@"\Microsoft\Windows\windows defender\Windows Defender Cache Maintenance")]
    [InlineData(@"\Microsoft\Windows\WindowsUpdate\Scheduled Start")]
    [InlineData(@"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan")]
    [InlineData(@"\Microsoft\Windows\SystemRestore\SR")]
    public async Task A_protection_or_update_task_of_windows_is_never_switched_off_but_may_be_switched_on(string path)
    {
        var system = new FakeSystem();
        system.TasksPresent.Add(path);

        Assert.Equal(["task-protected"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskEnabled, Path = path, Enabled = false })));
        Assert.Empty(system.Calls);

        Assert.Equal(["ok"], Details(await Run(system, new StartupChangeRequest { Action = StartupChangeRequest.TaskEnabled, Path = path, Enabled = true })));
        Assert.Equal([$"task {path}=True"], system.Calls);
    }

    [Fact]
    public async Task One_bad_item_refuses_the_whole_job_and_nothing_is_applied()
    {
        var system = new FakeSystem();

        var messages = await Run(system, Approved(), Approved(hive: "HKCU"));

        Assert.Equal(["job-refused", "hive"], Details(messages));
        Assert.Empty(system.Calls);
        Assert.All(messages.Where(m => m.Type == "result"), m => Assert.False(m.Success));
    }

    [Fact]
    public async Task More_than_fifty_items_an_unknown_action_and_an_unknown_property_are_refused()
    {
        var system = new FakeSystem();

        Assert.Equal(["too-many-items"], Details(await Run(system, Enumerable.Repeat(Approved(), 51).Cast<object>().ToArray())));
        Assert.Equal(["unknown-action"], Details(await Run(system, new StartupChangeRequest { Action = "run-program", Path = @"C:\x.exe" })));
        Assert.Equal(["item-0-malformed"], Details(await RunPayload(system,
            JsonDocument.Parse("""[{"action":"approved-set","command":"calc.exe"}]""").RootElement)));
        Assert.Equal(["payload-not-a-list"], Details(await RunPayload(system, JsonDocument.Parse("{}").RootElement)));
        Assert.Equal(["empty"], Details(await RunPayload(system, JsonDocument.Parse("[]").RootElement)));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_failing_item_reports_its_error_and_the_next_one_still_runs()
    {
        var system = new FakeSystem { Throw = new System.ComponentModel.Win32Exception(5) };

        var first = await Run(system, Approved());
        system.Throw = null;
        var second = await Run(system, Approved());

        var failed = first.Single(m => m.Type == "result");
        Assert.False(failed.Success);
        Assert.Equal(StartupWorker.FailedKey, failed.Error);
        Assert.True(second.Single(m => m.Type == "result").Success);
    }

    [Fact]
    public void The_kind_is_recognised_exclusive_and_never_allowed_for_a_worker_the_service_started()
    {
        var job = new ElevatedJob { Id = "t", Kind = StartupWorker.ChangeKind, Exclusive = false, Payload = JsonSerializer.SerializeToElement(new { }, Json) };

        Assert.True(ElevatedWorker.IsRecognizedKind(StartupWorker.ChangeKind));
        Assert.True(ElevatedWorker.IsExclusiveJob(job));
        Assert.False(ViaServiceGate.Allows(StartupWorker.ChangeKind, job.Payload, new ServiceAdminScope { Updates = true }, out _));
    }

    [Fact]
    public void The_request_builders_name_only_the_entry_never_a_path_or_command()
    {
        var run = new StartupEntry
        {
            Kind = StartupKind.App, Location = StartupLocation.RunMachine32, Scope = StartupScope.Machine,
            Name = "Tool", DisplayName = "Tool", Command = @"""C:\Tool\tool.exe"" -x", ExecutablePath = @"C:\Tool\tool.exe", Enabled = true,
        };

        var request = StartupChanger.SwitchRequest(run, enabled: false)!;

        Assert.Equal(StartupChangeRequest.ApprovedSet, request.Action);
        Assert.Equal("Run32", StartupWorker.ApprovedKeyOf(request));
        Assert.Equal("Tool", request.Name);
        Assert.Null(request.Path);
        Assert.DoesNotContain("tool.exe", JsonSerializer.Serialize(request, Json));
        Assert.Null(StartupChanger.SwitchRequest(run with { Location = StartupLocation.RunUser, Scope = StartupScope.User }, false));
    }
}
