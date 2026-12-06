using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Tests;

/// <summary>Schema 3: the scan interval, AC and metered switches move into <c>automation</c>; the automation
/// section is clamped on load.</summary>
public class AutomationSettingsMigrationTests : IDisposable
{
    private readonly string _dir = TestTempRun.Create("wu-automation-migration-");
    private readonly LoggingService _logging = new();

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private SettingsService Load(string json)
    {
        File.WriteAllText(SettingsPath, json);
        return new SettingsService(_logging, SettingsPath);
    }

    [Fact]
    public void A_week_interval_and_the_ac_switch_move_into_automation_and_leave_the_file()
    {
        var service = Load("""
            { "schemaVersion": 2, "scan": { "intervalMinutes": 10080, "onlyOnAc": true, "respectMetered": false, "onStart": false } }
            """);

        Assert.Equal(ScheduleKind.Interval, service.Current.Automation.ScanSchedule.Kind);
        Assert.Equal(168, service.Current.Automation.ScanSchedule.IntervalHours);
        Assert.True(service.Current.Automation.Conditions.OnlyOnAc);
        Assert.False(service.Current.Automation.Conditions.RespectMetered);
        Assert.False(service.Current.Scan.OnStart);
        Assert.Equal(AppSettings.CurrentSchemaVersion, service.Current.SchemaVersion);

        service.Save();
        var written = File.ReadAllText(SettingsPath);
        Assert.DoesNotContain("intervalMinutes", written);
        Assert.Contains("\"automation\"", written);
        using var document = System.Text.Json.JsonDocument.Parse(written);
        var scan = document.RootElement.GetProperty("scan");
        Assert.False(scan.TryGetProperty("onlyOnAc", out _));
        Assert.False(scan.TryGetProperty("respectMetered", out _));
    }

    [Theory]
    [InlineData(360, 6)]
    [InlineData(720, 12)]
    [InlineData(1440, 24)]
    [InlineData(30, 1)]
    public void An_interval_in_minutes_becomes_whole_hours_of_at_least_one(int minutes, int hours)
    {
        var service = Load($$"""{ "schemaVersion": 2, "scan": { "intervalMinutes": {{minutes}} } }""");

        Assert.Equal(ScheduleKind.Interval, service.Current.Automation.ScanSchedule.Kind);
        Assert.Equal(hours, service.Current.Automation.ScanSchedule.IntervalHours);
    }

    [Fact]
    public void An_interval_of_zero_turns_the_scan_schedule_off()
    {
        var service = Load("""{ "schemaVersion": 2, "scan": { "intervalMinutes": 0 } }""");

        Assert.Equal(ScheduleKind.Off, service.Current.Automation.ScanSchedule.Kind);
    }

    [Fact]
    public void A_version_1_file_runs_both_steps()
    {
        var service = Load("""{ "schemaVersion": 1, "scan": { "intervalMinutes": 720, "onlyOnAc": true } }""");

        Assert.Equal(AppSettings.CurrentSchemaVersion, service.Current.SchemaVersion);
        Assert.Equal(12, service.Current.Automation.ScanSchedule.IntervalHours);
        Assert.True(service.Current.Automation.Conditions.OnlyOnAc);
        Assert.Contains("publisher", service.Current.Ui.Tables["main"].HiddenColumns);
    }

    [Fact]
    public void A_version_3_file_keeps_its_automation_values_untouched()
    {
        var service = Load("""
            { "schemaVersion": 3, "automation": { "scanSchedule": { "kind": 2, "timeOfDay": "07:30" }, "conditions": { "onlyOnAc": true } } }
            """);

        Assert.Equal(ScheduleKind.Daily, service.Current.Automation.ScanSchedule.Kind);
        Assert.Equal("07:30", service.Current.Automation.ScanSchedule.TimeOfDay);
        Assert.True(service.Current.Automation.Conditions.OnlyOnAc);
    }

    [Fact]
    public void A_time_of_day_that_is_not_a_time_falls_back_to_eight()
    {
        var service = Load("""{ "schemaVersion": 3, "automation": { "scanSchedule": { "kind": 2, "timeOfDay": "25:99" } } }""");

        Assert.Equal("08:00", service.Current.Automation.ScanSchedule.TimeOfDay);
    }

    [Fact]
    public void Eleven_cleanup_plans_are_cut_to_ten_and_an_empty_id_gets_a_new_one()
    {
        var plans = string.Join(",", Enumerable.Range(0, 11).Select(i => $$"""{ "id": "{{(i == 0 ? "" : "p" + i)}}", "profileId": "x" }"""));
        var service = Load($$"""{ "schemaVersion": 3, "automation": { "cleanupPlans": [ {{plans}} ] } }""");

        Assert.Equal(10, service.Current.Automation.CleanupPlans.Count);
        Assert.All(service.Current.Automation.CleanupPlans, plan => Assert.False(string.IsNullOrEmpty(plan.Id)));
    }

    [Fact]
    public void Out_of_range_numbers_and_enums_are_pulled_back()
    {
        var service = Load("""
            { "schemaVersion": 3, "automation": {
                "startupDelayMinutes": 7,
                "scanSchedule": { "kind": 42, "intervalHours": 9999, "logonDelayMinutes": -5, "day": 99 },
                "update": { "mode": 9, "listedKeys": ["a:b", "A:B", "", null, "c:d"] } },
              "startupManager": { "lastTab": "nonsense", "pins": [ null, { "location": "HKCU", "name": "n" }, { "location": "", "name": "" } ] } }
            """);

        var automation = service.Current.Automation;
        Assert.Equal(5, automation.StartupDelayMinutes);
        Assert.Equal(ScheduleKind.Interval, automation.ScanSchedule.Kind);
        Assert.Equal(720, automation.ScanSchedule.IntervalHours);
        Assert.Equal(0, automation.ScanSchedule.LogonDelayMinutes);
        Assert.Equal(DayOfWeek.Monday, automation.ScanSchedule.Day);
        Assert.Equal(AutomationMode.Ask, automation.Update.Mode);
        Assert.Equal(["a:b", "c:d"], automation.Update.ListedKeys);
        Assert.Equal("apps", service.Current.StartupManager.LastTab);
        Assert.Single(service.Current.StartupManager.Pins);
    }

    [Fact]
    public void Explicit_nulls_for_the_new_sections_fall_back_to_defaults()
    {
        var service = Load("""{ "schemaVersion": 3, "automation": null, "startupManager": null }""");

        Assert.NotNull(service.Current.Automation.Conditions);
        Assert.NotNull(service.Current.StartupManager.Pins);
    }
}
