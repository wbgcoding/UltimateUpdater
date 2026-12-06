using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

/// <summary>A message after an automatic scan comes only when something new arrived, and names it.</summary>
[Collection("UiLanguage")]
public sealed class NotificationServiceNewOnlyTests : IDisposable
{
    private readonly string _dir = TestTempRun.Create("wu-notify-new-");
    private readonly List<string> _raised = [];
    private readonly SettingsService _settings;
    private readonly AutomationStateStore _state;
    private readonly NotificationService _service;

    public NotificationServiceNewOnlyTests()
    {
        LocalizationService.Instance.Apply("en");
        var logging = new LoggingService();
        _settings = new SettingsService(logging, Path.Combine(_dir, "settings.json"));
        _state = new AutomationStateStore(logging, Path.Combine(_dir, "automation-state.json"));
        _service = new NotificationService(_settings, logging, _state) { RaiseWithoutApplicationForTest = true };
        _service.NotificationRequested += (_, message) => _raised.Add(message);
    }

    public void Dispose()
    {
        QuietMode.OverrideForTest = null;
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    // Set per call: an async-local value set in the constructor need not reach the test method.
    private void Send(IReadOnlyList<(string Key, string Name, string? Version, bool Critical)> rows)
    {
        QuietMode.OverrideForTest = () => false;
        _service.NotifyUpdatesFound(rows);
    }

    private static (string Key, string Name, string? Version, bool Critical) Row(string name, string? version, bool critical = false) =>
        ($"winget:{name}:{version}", name, version, critical);

    [Fact]
    public void Three_new_rows_give_one_message_naming_the_first_and_counting_the_rest()
    {
        Send([Row("B", "1"), Row("A", "2"), Row("C", "3")]);

        Assert.Equal(["A 2 and 2 more"], _raised);
    }

    [Fact]
    public void The_same_rows_a_second_time_give_no_message()
    {
        var rows = new[] { Row("A", "2"), Row("B", "1"), Row("C", "3") };
        Send(rows);
        _raised.Clear();

        Send(rows);

        Assert.Empty(_raised);
    }

    [Fact]
    public void One_more_row_gives_a_message_about_that_row_alone()
    {
        var rows = new List<(string Key, string Name, string? Version, bool Critical)> { Row("A", "2"), Row("B", "1"), Row("C", "3") };
        Send(rows);
        _raised.Clear();

        rows.Add(Row("D", "5"));
        Send(rows);

        Assert.Equal(["D 5 is available"], _raised);
    }

    [Fact]
    public void A_new_version_of_a_known_package_counts_as_new()
    {
        Send([Row("A", "2")]);
        _raised.Clear();

        Send([Row("A", "3")]);

        Assert.Equal(["A 3 is available"], _raised);
    }

    [Fact]
    public void Critical_rows_come_first_and_are_counted()
    {
        Send([Row("A", "1"), Row("Z", "9", critical: true), Row("M", "4", critical: true)]);

        Assert.Equal(["M 4 and 2 more (2 critical)"], _raised);
    }

    [Fact]
    public void A_single_critical_row_says_so()
    {
        Send([Row("A", "1", critical: true)]);

        Assert.Equal(["A 1 is available (critical)"], _raised);
    }

    [Fact]
    public void An_empty_version_leaves_no_gap_in_the_sentence()
    {
        Send([Row("A", null), Row("B", null)]);

        Assert.Equal(["A and 1 more"], _raised);
    }

    [Fact]
    public void Critical_only_stays_silent_when_the_new_rows_are_not_critical()
    {
        _settings.Current.Notify.CriticalOnly = true;

        Send([Row("A", "1"), Row("B", "2")]);

        Assert.Empty(_raised);
    }

    [Fact]
    public void Critical_only_reports_just_the_new_critical_rows()
    {
        _settings.Current.Notify.CriticalOnly = true;

        Send([Row("A", "1"), Row("B", "2", critical: true)]);

        Assert.Equal(["B 2 is available (critical)"], _raised);
    }

    [Fact]
    public void With_the_notification_switched_off_nothing_is_said()
    {
        _settings.Current.Notify.OnFound = false;

        Send([Row("A", "1")]);

        Assert.Empty(_raised);
    }

    [Fact]
    public void Rows_already_told_about_are_stored_so_a_later_scan_stays_quiet()
    {
        Send([Row("A", "1"), Row("B", "2")]);

        var known = _state.LoadNotifiedKeys();

        Assert.Contains("winget:A:1", known);
        Assert.Contains("winget:B:2", known);
    }
}
