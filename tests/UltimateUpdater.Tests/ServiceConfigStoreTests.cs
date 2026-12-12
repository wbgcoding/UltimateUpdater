using System.Text;
using System.Text.Json;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

/// <summary>The rules a service config must meet, pure: the same checks run before a write and after a read.</summary>
public class ServiceConfigStoreTests
{
    private static readonly IReadOnlySet<string> AdminRows = new HashSet<string> { "windows-temp", "update-cache" };

    private static IReadOnlySet<string> Rows() => AdminRows;

    private static ServiceConfig Valid() => new()
    {
        StartupDelayMinutes = 5,
        Jobs =
        [
            new ServiceJob
            {
                JobId = "scan",
                Schedule = new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 12 },
            },
            new ServiceJob
            {
                JobId = "update",
                Mode = AutomationMode.Automatic,
                OnlyOnAc = true,
                Schedule = new AutomationSchedule { Kind = ScheduleKind.Weekly, Day = DayOfWeek.Friday, TimeOfDay = "21:30" },
            },
        ],
        AdminScope = new ServiceAdminScope
        {
            Updates = true,
            CleanupRowIds = ["windows-temp"],
            CustomTasks = [new AdminTaskEntry { TaskId = "my-task", Sha256 = new string('a', 64) }],
        },
    };

    private static bool IsValid(ServiceConfig config) => ServiceConfigValidator.TryValidate(config, Rows, out _);

    [Fact]
    public void A_config_survives_writing_and_reading_and_stays_valid()
    {
        var bytes = ServiceConfigValidator.Serialize(Valid());
        var back = ServiceConfigValidator.Parse(bytes);

        Assert.NotNull(back);
        Assert.True(IsValid(back));
        Assert.Equal(["scan", "update"], back.Jobs.Select(job => job.JobId));
        Assert.Equal(DayOfWeek.Friday, back.Jobs[1].Schedule.Day);
        Assert.Equal(AutomationMode.Automatic, back.Jobs[1].Mode);
        Assert.Equal(["windows-temp"], back.AdminScope.CleanupRowIds);
        Assert.Equal(ServiceConfigBuilder.Hash(Valid()), ServiceConfigBuilder.Hash(back));
    }

    [Theory]
    [InlineData("{\"schema\":1,\"sid\":\"S-1-5-18\"}")]
    [InlineData("{\"schema\":1,\"jobs\":[{\"jobId\":\"scan\",\"command\":\"calc\"}]}")]
    [InlineData("{\"schema\":1,\"jobs\":[{\"jobId\":\"scan\",\"mode\":1}]}")]
    [InlineData("{\"schema\":\"one\"}")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("")]
    public void A_config_with_an_unknown_member_a_number_for_a_word_or_no_object_is_refused(string text)
    {
        Assert.Null(ServiceConfigValidator.Parse(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void A_file_over_the_size_limit_is_refused_before_it_is_parsed()
    {
        var padded = "{\"schema\":1}" + new string(' ', ServiceConfig.MaxBytes);

        Assert.Null(ServiceConfigValidator.Parse(Encoding.UTF8.GetBytes(padded)));
        Assert.NotNull(ServiceConfigValidator.Parse(Encoding.UTF8.GetBytes("{\"schema\":1}")));
    }

    [Theory]
    [InlineData("scan", true)]
    [InlineData("update", true)]
    [InlineData("cleanup-0f1e2d3c", true)]
    [InlineData("task-my-task", true)]
    [InlineData("startup-guard", true)]
    [InlineData("evil", false)]
    [InlineData("cleanup-", false)]
    [InlineData("scan --elevated", false)]
    [InlineData("..\\\\scan", false)]
    [InlineData("SCAN", false)]
    [InlineData("", false)]
    public void Only_a_job_id_the_background_launch_accepts_counts(string id, bool accepted)
    {
        var config = Valid();
        config.Jobs.RemoveAt(1);
        config.Jobs[0].JobId = id;

        Assert.Equal(accepted, IsValid(config));
    }

    [Fact]
    public void A_job_listed_twice_is_refused()
    {
        var config = Valid();
        config.Jobs[1].JobId = "scan";

        Assert.False(IsValid(config));
    }

    [Theory]
    [InlineData(0, "08:00", 10, false)]
    [InlineData(721, "08:00", 10, false)]
    [InlineData(720, "08:00", 10, true)]
    [InlineData(24, "25:00", 10, false)]
    [InlineData(24, "8:00", 10, false)]
    [InlineData(24, "08:60", 10, false)]
    [InlineData(24, "23:59", 10, true)]
    [InlineData(24, "08:00", -1, false)]
    [InlineData(24, "08:00", 241, false)]
    [InlineData(24, "08:00", 240, true)]
    public void A_schedule_outside_its_ranges_is_refused(int hours, string time, int logonDelay, bool accepted)
    {
        var config = Valid();
        config.Jobs[0].Schedule = new AutomationSchedule
        {
            Kind = ScheduleKind.Daily, IntervalHours = hours, TimeOfDay = time, LogonDelayMinutes = logonDelay,
        };

        Assert.Equal(accepted, IsValid(config));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(240, true)]
    [InlineData(241, false)]
    public void The_startup_delay_has_a_range(int minutes, bool accepted)
    {
        var config = Valid();
        config.StartupDelayMinutes = minutes;

        Assert.Equal(accepted, IsValid(config));
    }

    [Fact]
    public void Another_schema_number_is_refused()
    {
        var config = Valid();
        config.Schema = 2;

        Assert.False(IsValid(config));
    }

    [Fact]
    public void A_cleanup_row_that_is_not_an_admin_row_of_the_catalogue_is_refused()
    {
        var config = Valid();
        config.AdminScope.CleanupRowIds = ["windows-temp", "user-temp"];
        Assert.False(IsValid(config));

        config.AdminScope.CleanupRowIds = ["windows-temp", "windows-temp"];
        Assert.False(IsValid(config));

        config.AdminScope.CleanupRowIds = ["update-cache", "windows-temp"];
        Assert.True(IsValid(config));
    }

    [Fact]
    public void The_admin_rows_are_only_looked_up_when_the_config_lists_any()
    {
        var config = Valid();
        config.AdminScope.CleanupRowIds = [];
        var called = false;

        Assert.True(ServiceConfigValidator.TryValidate(config, () => { called = true; return AdminRows; }, out _));
        Assert.False(called);
    }

    [Theory]
    [InlineData("my-task", "abc", false)]
    [InlineData("My Task", "0000000000000000000000000000000000000000000000000000000000000000", false)]
    [InlineData("my-task", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
    [InlineData("my-task", "0000000000000000000000000000000000000000000000000000000000000000", true)]
    public void An_own_task_entry_needs_an_id_and_a_lowercase_sha256(string id, string hash, bool accepted)
    {
        var config = Valid();
        config.AdminScope.CustomTasks = [new AdminTaskEntry { TaskId = id, Sha256 = hash }];

        Assert.Equal(accepted, IsValid(config));
    }

    [Fact]
    public void Nothing_scheduled_and_nothing_allowed_is_the_empty_config()
    {
        Assert.True(ServiceConfigValidator.IsEmpty(new ServiceConfig()));
        Assert.False(ServiceConfigValidator.IsEmpty(Valid()));
        Assert.False(ServiceConfigValidator.IsEmpty(new ServiceConfig { AdminScope = new ServiceAdminScope { Updates = true } }));
    }

    [Theory]
    [InlineData("S-1-5-21-1004336348-1177238915-682003330-1001", true)]
    [InlineData("S-1-5-18", true)]
    [InlineData("s-1-5-18", false)]
    [InlineData("S-1-5-18.json", false)]
    [InlineData("..", false)]
    [InlineData("notes", false)]
    [InlineData("", false)]
    public void Only_a_security_identifier_is_an_account_file_name(string name, bool accepted)
    {
        Assert.Equal(accepted, ServiceConfigStore.IsSid(name));
    }

    [Fact]
    public void A_job_never_carries_the_account_it_is_stored_for()
    {
        var payload = JsonDocument.Parse("{\"schema\":1,\"sid\":\"S-1-5-32-544\"}").RootElement;
        var folders = new ServiceFolders(Path.Combine(Path.GetTempPath(), "never-created-" + Guid.NewGuid()));

        var ok = ServiceConfigWorker.TryApply(
            payload, new LoggingService(), folders, "S-1-5-21-1-2-3-1001", Rows, out var error);

        Assert.False(ok);
        Assert.NotNull(error);
        Assert.False(Directory.Exists(folders.AppRoot));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    public void A_job_without_a_config_object_writes_nothing(string json)
    {
        var folders = new ServiceFolders(Path.Combine(Path.GetTempPath(), "never-created-" + Guid.NewGuid()));

        var ok = ServiceConfigWorker.TryApply(
            JsonDocument.Parse(json).RootElement, new LoggingService(), folders, "S-1-5-21-1-2-3-1001", Rows, out _);

        Assert.False(ok);
        Assert.False(Directory.Exists(folders.AppRoot));
    }

    [Fact]
    public async Task A_refused_config_sends_the_reason_as_a_log_line_before_the_result()
    {
        var config = Valid();
        config.Jobs[0].Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily, IntervalHours = 0, TimeOfDay = "08:00" };
        var payload = JsonSerializer.SerializeToElement(config, ServiceConfigValidator.Json);
        var folders = new ServiceFolders(Path.Combine(Path.GetTempPath(), "never-created-" + Guid.NewGuid()));
        var buffer = new MemoryStream();
        var writer = new StreamWriter(buffer, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        await UltimateUpdater.Services.Elevation.ElevatedWorker.RunWithJobLogAsync(() =>
        {
            ServiceConfigWorker.RunJob(
                payload, writer, "job1",
                new LoggingService(UltimateUpdater.Services.Elevation.ElevatedWorker.CollectLog),
                folders, "S-1-5-21-1-2-3-1001", Rows);
            return Task.CompletedTask;
        });

        buffer.Position = 0;
        var lines = new StreamReader(buffer).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var log = Array.FindIndex(lines, l => l.Contains("\"type\":\"log\"") && l.Contains("refused or failed"));
        var result = Array.FindIndex(lines, l => l.Contains("\"type\":\"result\""));
        Assert.True(log >= 0, "the reason reaches the app as a log line");
        Assert.True(result > log, "the log line comes before the result");
        Assert.Contains("\"success\":false", lines[result]);
        Assert.False(Directory.Exists(folders.AppRoot));
    }

    [Fact]
    public void The_worker_knows_the_config_kind_and_no_look_alike()
    {
        Assert.True(UltimateUpdater.Services.Elevation.ElevatedWorker.IsRecognizedKind("service-config"));
        Assert.False(UltimateUpdater.Services.Elevation.ElevatedWorker.IsRecognizedKind("service-configs"));
    }

    private static AutomationSettings Settings(Action<AutomationSettings>? change = null)
    {
        var settings = new AutomationSettings
        {
            BackgroundTasks = true,
            ScanSchedule = new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 6 },
            StartupDelayMinutes = 5,
        };
        change?.Invoke(settings);
        return settings;
    }

    private static IReadOnlySet<string> Ticked(string profile) => profile switch
    {
        "full" => new HashSet<string> { "windows-temp", "user-temp", "update-cache" },
        _ => new HashSet<string>(),
    };

    [Fact]
    public void Without_background_tasks_the_built_config_is_empty()
    {
        var config = ServiceConfigBuilder.Build(Settings(a => a.BackgroundTasks = false), false, Ticked, AdminRows);

        Assert.True(ServiceConfigValidator.IsEmpty(config));
    }

    [Fact]
    public void Only_the_admin_rows_of_an_automatic_plan_enter_the_admin_scope()
    {
        var automation = Settings(a =>
        {
            a.CleanupPlans =
            [
                new CleanupPlan { Id = "aaaa", ProfileId = "full", Mode = AutomationMode.Automatic, Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } },
                new CleanupPlan { Id = "bbbb", ProfileId = "full", Mode = AutomationMode.Ask, Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } },
            ];
        });

        var config = ServiceConfigBuilder.Build(automation, false, Ticked, AdminRows);

        Assert.Equal(["update-cache", "windows-temp"], config.AdminScope.CleanupRowIds);
        Assert.False(config.AdminScope.Updates);
        Assert.Equal(["scan", "cleanup-aaaa", "cleanup-bbbb"], config.Jobs.Select(job => job.JobId));
        Assert.True(IsValid(config));
    }

    [Fact]
    public void A_timer_whose_own_task_is_gone_is_not_in_the_service_config()
    {
        var daily = new AutomationSchedule { Kind = ScheduleKind.Daily };
        var automation = Settings(a =>
        {
            a.CustomTaskTimers.Add(new CustomTaskTimer { TaskId = "t1", Schedule = daily });
            a.CustomTaskTimers.Add(new CustomTaskTimer { TaskId = "t2", Schedule = daily });
        });

        var config = ServiceConfigBuilder.Build(automation, false, Ticked, AdminRows, customTaskExists: id => id == "t1");

        Assert.Contains("task-t1", config.Jobs.Select(job => job.JobId));
        Assert.DoesNotContain("task-t2", config.Jobs.Select(job => job.JobId));
    }

    [Fact]
    public void An_ask_only_setup_grants_the_service_nothing_elevated()
    {
        var automation = Settings(a =>
        {
            a.Update.Enabled = true;
            a.Update.Mode = AutomationMode.Ask;
            a.CleanupPlans = [new CleanupPlan { Id = "aaaa", ProfileId = "full", Mode = AutomationMode.Ask, Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } }];
        });

        var config = ServiceConfigBuilder.Build(automation, false, Ticked, AdminRows);

        Assert.False(config.AdminScope.Updates);
        Assert.Empty(config.AdminScope.CleanupRowIds);
    }

    [Fact]
    public void An_automatic_update_run_allows_admin_updates_and_a_disabled_one_does_not()
    {
        var enabled = Settings(a =>
        {
            a.Update.Enabled = true;
            a.Update.Mode = AutomationMode.Automatic;
        });
        var disabled = Settings(a =>
        {
            a.Update.Enabled = false;
            a.Update.Mode = AutomationMode.Automatic;
        });

        Assert.True(ServiceConfigBuilder.Build(enabled, false, Ticked, AdminRows).AdminScope.Updates);
        Assert.False(ServiceConfigBuilder.Build(disabled, false, Ticked, AdminRows).AdminScope.Updates);
    }

    [Fact]
    public void The_hash_follows_the_content()
    {
        var first = ServiceConfigBuilder.Build(Settings(), false, Ticked, AdminRows);
        var same = ServiceConfigBuilder.Build(Settings(), false, Ticked, AdminRows);
        var changed = ServiceConfigBuilder.Build(Settings(a => a.Conditions.OnlyOnAc = true), false, Ticked, AdminRows);
        var guard = ServiceConfigBuilder.Build(Settings(), true, Ticked, AdminRows);

        Assert.Equal(ServiceConfigBuilder.Hash(first), ServiceConfigBuilder.Hash(same));
        Assert.NotEqual(ServiceConfigBuilder.Hash(first), ServiceConfigBuilder.Hash(changed));
        Assert.NotEqual(ServiceConfigBuilder.Hash(first), ServiceConfigBuilder.Hash(guard));
        Assert.Contains("startup-guard", guard.Jobs.Select(job => job.JobId));
        Assert.Matches("^[0-9a-f]{64}$", ServiceConfigBuilder.Hash(first));
    }
}
