using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

public class AutomationTaskSyncTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const string Exe = @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe";

    private sealed class FakeClient : ITaskSchedulerClient
    {
        public Dictionary<string, string> Tasks { get; } = [];
        public List<string> Upserts { get; } = [];
        public List<string> Deletes { get; } = [];
        public bool RefuseUpsert { get; set; }

        public IReadOnlyList<OwnTask> ListOwn() => Tasks.Select(pair => new OwnTask(pair.Key, pair.Value)).ToList();

        public bool Upsert(string name, string xml, out string? error)
        {
            Upserts.Add(name);
            error = RefuseUpsert ? "refused" : null;
            if (RefuseUpsert)
                return false;

            Tasks[name] = xml;
            return true;
        }

        public bool Delete(string name)
        {
            Deletes.Add(name);
            return Tasks.Remove(name);
        }
    }

    private static string Name(string kind) => $"UltimateUpdater {kind} {Sid}";

    private static AutomationSettings Settings(Action<AutomationSettings>? change = null)
    {
        var settings = new AutomationSettings
        {
            BackgroundTasks = true,
            ScanSchedule = new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 12 },
        };
        change?.Invoke(settings);
        return settings;
    }

    private static AutomationTaskSync Sync(
        FakeClient client, AutomationSettings settings, bool serviceRoute = false, string exe = Exe,
        StartupManagerSettings? startup = null) =>
        new(client, () => settings, () => startup ?? new StartupManagerSettings(), () => serviceRoute, null, Sid, () => exe,
            () => new DateTime(2026, 12, 6, 10, 0, 0));

    private static void Seed(FakeClient client, AutomationSettings settings, string exe = Exe)
    {
        foreach (var (name, request) in AutomationTaskSync.Desired(settings, new StartupManagerSettings(), exe, Sid))
            client.Tasks[name] = AutomationTaskXml.Build(request, new DateTime(2026, 1, 1));
    }

    [Fact]
    public async Task Switched_off_deletes_every_own_task_and_creates_none()
    {
        var client = new FakeClient();
        client.Tasks[Name("Scan")] = "<x/>";
        client.Tasks[Name("Update")] = "<x/>";

        await Sync(client, Settings(s => s.BackgroundTasks = false)).SyncAsync();

        Assert.Empty(client.Tasks);
        Assert.Empty(client.Upserts);
    }

    [Fact]
    public async Task An_active_service_route_deletes_all_own_tasks_and_upserts_none()
    {
        var client = new FakeClient();
        var settings = Settings();
        Seed(client, settings);

        await Sync(client, settings, serviceRoute: true).SyncAsync();

        Assert.Empty(client.Tasks);
        Assert.Empty(client.Upserts);
    }

    [Fact]
    public async Task Two_cleanup_plans_with_one_disabled_make_one_cleanup_task()
    {
        var client = new FakeClient();
        var settings = Settings(s =>
        {
            s.CleanupPlans.Add(new CleanupPlan { Id = "aaa111", Enabled = true });
            s.CleanupPlans.Add(new CleanupPlan { Id = "bbb222", Enabled = false });
        });

        await Sync(client, settings).SyncAsync();

        Assert.Contains(Name("Cleanup-aaa111"), client.Tasks.Keys);
        Assert.DoesNotContain(Name("Cleanup-bbb222"), client.Tasks.Keys);
        Assert.Contains(Name("Scan"), client.Tasks.Keys);
        Assert.Equal(2, client.Tasks.Count);
    }

    [Fact]
    public async Task Update_task_exists_only_when_automatic_updates_are_enabled_with_a_schedule()
    {
        var client = new FakeClient();
        var settings = Settings(s => s.Update = new AutoUpdateSettings { Enabled = true, Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } });

        await Sync(client, settings).SyncAsync();
        Assert.Contains(Name("Update"), client.Tasks.Keys);

        settings.Update.Enabled = false;
        await Sync(client, settings).SyncAsync();
        Assert.DoesNotContain(Name("Update"), client.Tasks.Keys);
    }

    [Fact]
    public async Task Custom_timers_and_the_startup_guard_get_tasks_and_unsafe_ids_get_none()
    {
        var client = new FakeClient();
        var settings = Settings(s =>
        {
            s.CustomTaskTimers.Add(new CustomTaskTimer { TaskId = "t1", Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } });
            s.CustomTaskTimers.Add(new CustomTaskTimer { TaskId = "Bad Id!", Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } });
        });
        var startup = new StartupManagerSettings { Pins = [new StartupPin { Name = "x", Location = "y" }] };

        await Sync(client, settings, startup: startup).SyncAsync();

        Assert.Contains(Name("Task-t1"), client.Tasks.Keys);
        Assert.Contains(Name("StartupGuard"), client.Tasks.Keys);
        Assert.Equal(3, client.Tasks.Count);
        Assert.Contains("PT1M", client.Tasks[Name("StartupGuard")]);
    }

    [Fact]
    public void A_timer_whose_own_task_is_gone_gets_no_scheduler_task()
    {
        var daily = new AutomationSchedule { Kind = ScheduleKind.Daily };
        var settings = Settings(s =>
        {
            s.CustomTaskTimers.Add(new CustomTaskTimer { TaskId = "t1", Schedule = daily });
            s.CustomTaskTimers.Add(new CustomTaskTimer { TaskId = "t2", Schedule = daily });
        });

        var wanted = AutomationTaskSync.Desired(settings, new StartupManagerSettings(), Exe, Sid, id => id == "t1");

        Assert.Contains(Name("Task-t1"), wanted.Keys);
        Assert.DoesNotContain(Name("Task-t2"), wanted.Keys);
    }

    [Fact]
    public async Task An_unchanged_task_is_not_rewritten_even_when_windows_reformats_its_xml()
    {
        var client = new FakeClient();
        var settings = Settings();
        Seed(client, settings);
        client.Tasks[Name("Scan")] = client.Tasks[Name("Scan")].Replace("\n", "\r\n").Replace("  <", " <");

        await Sync(client, settings).SyncAsync();

        Assert.Empty(client.Upserts);
        Assert.Empty(client.Deletes);
    }

    [Fact]
    public async Task A_moved_exe_rewrites_the_task()
    {
        var client = new FakeClient();
        var settings = Settings();
        Seed(client, settings);

        await Sync(client, settings, exe: @"D:\Portable\UltimateUpdater.exe").SyncAsync();

        Assert.Equal([Name("Scan")], client.Upserts);
        Assert.Contains(@"D:\Portable\UltimateUpdater.exe", client.Tasks[Name("Scan")]);
    }

    [Fact]
    public async Task A_changed_schedule_rewrites_the_task()
    {
        var client = new FakeClient();
        var settings = Settings();
        Seed(client, settings);
        settings.ScanSchedule.IntervalHours = 3;

        await Sync(client, settings).SyncAsync();

        Assert.Equal([Name("Scan")], client.Upserts);
    }

    [Fact]
    public async Task Remove_all_deletes_every_own_task()
    {
        var client = new FakeClient();
        var settings = Settings(s => s.CleanupPlans.Add(new CleanupPlan { Id = "p1" }));
        Seed(client, settings);
        Assert.Equal(2, client.Tasks.Count);

        await Sync(client, settings).RemoveAllAsync();

        Assert.Empty(client.Tasks);
    }

    [Fact]
    public async Task A_refused_task_sets_the_last_error_and_a_good_run_clears_it()
    {
        var client = new FakeClient { RefuseUpsert = true };
        var sync = Sync(client, Settings());
        var raised = 0;
        sync.LastErrorChanged += () => raised++;

        await sync.SyncAsync();
        Assert.Equal("refused", sync.LastError);

        client.RefuseUpsert = false;
        await sync.SyncAsync();
        Assert.Null(sync.LastError);
        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task Without_an_exe_path_nothing_is_created_and_the_error_says_so()
    {
        var client = new FakeClient();
        var sync = Sync(client, Settings(), exe: "");

        await sync.SyncAsync();

        Assert.Empty(client.Upserts);
        Assert.NotNull(sync.LastError);
    }
}
