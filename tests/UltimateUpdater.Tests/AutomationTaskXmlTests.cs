using System.Xml.Linq;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

public class AutomationTaskXmlTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private static readonly XNamespace Ns = AutomationTaskXml.Namespace;
    private static readonly DateTime Start = new(2026, 12, 6, 14, 30, 0);

    private static AutomationTaskRequest Request(
        AutomationSchedule schedule, string job = "scan", bool onlyOnAc = false, string exe = @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe") =>
        new(job, schedule, onlyOnAc, exe, Sid);

    private static XElement Parse(AutomationTaskRequest request) => XDocument.Parse(AutomationTaskXml.Build(request, Start)).Root!;

    private static XElement Trigger(XElement task) => Assert.Single(task.Element(Ns + "Triggers")!.Elements());

    [Fact]
    public void An_interval_is_a_time_trigger_with_a_repetition_in_hours()
    {
        var trigger = Trigger(Parse(Request(new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 6 })));

        Assert.Equal(Ns + "TimeTrigger", trigger.Name);
        Assert.Equal("PT6H", trigger.Element(Ns + "Repetition")!.Element(Ns + "Interval")!.Value);
        Assert.Equal("2026-12-06T14:30:00", trigger.Element(Ns + "StartBoundary")!.Value);
    }

    [Fact]
    public void A_daily_schedule_is_a_calendar_trigger_by_day_at_the_time_of_day()
    {
        var trigger = Trigger(Parse(Request(new AutomationSchedule { Kind = ScheduleKind.Daily, TimeOfDay = "07:45" })));

        Assert.Equal(Ns + "CalendarTrigger", trigger.Name);
        Assert.Equal("1", trigger.Element(Ns + "ScheduleByDay")!.Element(Ns + "DaysInterval")!.Value);
        Assert.Equal("2026-12-06T07:45:00", trigger.Element(Ns + "StartBoundary")!.Value);
    }

    [Fact]
    public void A_weekly_schedule_names_the_day()
    {
        var trigger = Trigger(Parse(Request(new AutomationSchedule { Kind = ScheduleKind.Weekly, Day = DayOfWeek.Friday, TimeOfDay = "21:00" })));

        var week = trigger.Element(Ns + "ScheduleByWeek")!;
        Assert.Equal("Friday", Assert.Single(week.Element(Ns + "DaysOfWeek")!.Elements()).Name.LocalName);
        Assert.Equal("1", week.Element(Ns + "WeeksInterval")!.Value);
    }

    [Fact]
    public void A_logon_schedule_is_a_logon_trigger_with_the_delay()
    {
        var trigger = Trigger(Parse(Request(new AutomationSchedule { Kind = ScheduleKind.AtLogon, LogonDelayMinutes = 10 })));

        Assert.Equal(Ns + "LogonTrigger", trigger.Name);
        Assert.Equal("PT10M", trigger.Element(Ns + "Delay")!.Value);
    }

    [Fact]
    public void A_logon_trigger_names_the_current_user_so_it_is_neither_any_user_nor_refused_to_a_standard_user()
    {
        var trigger = Trigger(Parse(Request(new AutomationSchedule { Kind = ScheduleKind.AtLogon, LogonDelayMinutes = 10 })));

        Assert.Equal(Sid, trigger.Element(Ns + "UserId")!.Value);
        Assert.Equal(["Enabled", "UserId", "Delay"], trigger.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void An_off_schedule_has_no_trigger()
    {
        Assert.Empty(Parse(Request(new AutomationSchedule { Kind = ScheduleKind.Off })).Element(Ns + "Triggers")!.Elements());
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public void Starting_on_battery_follows_only_on_ac(bool onlyOnAc, string expected)
    {
        var settings = Parse(Request(new AutomationSchedule { Kind = ScheduleKind.Daily }, onlyOnAc: onlyOnAc)).Element(Ns + "Settings")!;

        Assert.Equal(expected, settings.Element(Ns + "DisallowStartIfOnBatteries")!.Value);
        Assert.Equal("false", settings.Element(Ns + "StopIfGoingOnBatteries")!.Value);
    }

    [Fact]
    public void The_task_runs_below_normal_unelevated_as_the_signed_in_user_and_misses_catch_up()
    {
        var text = AutomationTaskXml.Build(Request(new AutomationSchedule { Kind = ScheduleKind.Daily }), Start);
        var task = XDocument.Parse(text).Root!;
        var settings = task.Element(Ns + "Settings")!;
        var principal = task.Element(Ns + "Principals")!.Element(Ns + "Principal")!;

        Assert.Equal("7", settings.Element(Ns + "Priority")!.Value);
        Assert.Equal("true", settings.Element(Ns + "StartWhenAvailable")!.Value);
        Assert.Equal("IgnoreNew", settings.Element(Ns + "MultipleInstancesPolicy")!.Value);
        // No limit: the run waits up to the logon delay plus 4 h for its conditions, then installs; a limit would kill it mid-install.
        Assert.Equal("PT0S", settings.Element(Ns + "ExecutionTimeLimit")!.Value);
        Assert.Equal("false", settings.Element(Ns + "Hidden")!.Value);
        Assert.Equal("false", settings.Element(Ns + "IdleSettings")!.Element(Ns + "StopOnIdleEnd")!.Value);
        Assert.Equal(Sid, principal.Element(Ns + "UserId")!.Value);
        Assert.Equal("InteractiveToken", principal.Element(Ns + "LogonType")!.Value);
        Assert.Equal("LeastPrivilege", principal.Element(Ns + "RunLevel")!.Value);
        Assert.DoesNotContain("HighestAvailable", text);
        Assert.DoesNotContain("Password", text);
    }

    [Fact]
    public void The_action_starts_the_exe_with_exactly_the_background_argument()
    {
        var exec = Parse(Request(new AutomationSchedule { Kind = ScheduleKind.Daily }))
            .Element(Ns + "Actions")!.Element(Ns + "Exec")!;

        Assert.Equal(@"C:\Program Files\Ultimate Updater\UltimateUpdater.exe", exec.Element(Ns + "Command")!.Value);
        Assert.Equal("--background scan", exec.Element(Ns + "Arguments")!.Value);
    }

    [Fact]
    public void A_path_with_an_ampersand_is_escaped_and_survives_parsing()
    {
        const string path = @"C:\Tom & Jerry <apps>\UltimateUpdater.exe";
        var text = AutomationTaskXml.Build(Request(new AutomationSchedule { Kind = ScheduleKind.Daily }, exe: path), Start);

        Assert.Contains("Tom &amp; Jerry &lt;apps&gt;", text);
        Assert.Equal(path, XDocument.Parse(text).Root!.Element(Ns + "Actions")!.Element(Ns + "Exec")!.Element(Ns + "Command")!.Value);
    }

    [Fact]
    public void The_fingerprint_is_stored_and_ignores_the_start_date_but_not_the_path_or_schedule()
    {
        var request = Request(new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 4 });
        var early = AutomationTaskXml.Build(request, Start);
        var late = AutomationTaskXml.Build(request, Start.AddDays(9));

        Assert.NotEqual(early, late);
        Assert.Equal(AutomationTaskXml.Fingerprint(request), AutomationTaskXml.ReadFingerprint(early));
        Assert.Equal(AutomationTaskXml.ReadFingerprint(early), AutomationTaskXml.ReadFingerprint(late));
        Assert.NotEqual(
            AutomationTaskXml.Fingerprint(request),
            AutomationTaskXml.Fingerprint(request with { ExePath = @"D:\Portable\UltimateUpdater.exe" }));
        Assert.NotEqual(
            AutomationTaskXml.Fingerprint(request),
            AutomationTaskXml.Fingerprint(Request(new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 5 })));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<not xml")]
    [InlineData("<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"></Task>")]
    public void A_missing_or_broken_fingerprint_reads_as_null(string? xml)
    {
        Assert.Null(AutomationTaskXml.ReadFingerprint(xml));
    }

    [Theory]
    [InlineData("scan", "Scan")]
    [InlineData("update", "Update")]
    [InlineData("startup-guard", "StartupGuard")]
    [InlineData("cleanup-abc-1", "Cleanup-abc-1")]
    [InlineData("task-x9", "Task-x9")]
    public void A_task_name_is_the_prefix_the_kind_and_the_sid(string jobId, string kind)
    {
        Assert.Equal($"UltimateUpdater {kind} {Sid}", TaskSchedulerClient.TaskName(jobId, Sid));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Scan")]
    [InlineData("cleanup-")]
    [InlineData("cleanup-A")]
    [InlineData("task-../x")]
    [InlineData("cleanup-0123456789012345678901234567890123456789x")]
    [InlineData("other")]
    public void An_unknown_or_unsafe_job_id_gets_no_task_name(string jobId)
    {
        Assert.Null(TaskSchedulerClient.TaskName(jobId, Sid));
    }

    [Fact]
    public void Only_the_apps_own_names_for_this_sid_count_as_own()
    {
        Assert.True(TaskSchedulerClient.IsOwnName($"UltimateUpdater Scan {Sid}", Sid));
        Assert.False(TaskSchedulerClient.IsOwnName($"UltimateUpdater Scan {Sid}-2", Sid));
        Assert.False(TaskSchedulerClient.IsOwnName($"UltimateUpdater Scan S-1-5-21-9-9-9-1", Sid));
        Assert.False(TaskSchedulerClient.IsOwnName($"OneDrive Scan {Sid}", Sid));
    }
}
