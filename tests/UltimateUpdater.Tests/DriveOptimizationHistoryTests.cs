using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The optimise event of the Application log: the drive is read from its "(X:)" part whatever the language, the newest time per drive wins.</summary>
public class DriveOptimizationHistoryTests
{
    private static string EventXml(string utc, string message) =>
        $"<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System>"
        + "<Provider Name='Microsoft-Windows-Defrag'/><EventID>258</EventID>"
        + $"<TimeCreated SystemTime='{utc}'/><Channel>Application</Channel></System>"
        + $"<EventData><Data>{message}</Data></EventData></Event>";

    [Theory]
    [InlineData("The storage optimizer successfully completed retrim on System (C:)", 'C')]
    [InlineData("Der Speicheroptimierer hat Defragmentierung auf Daten (D:) erfolgreich abgeschlossen.", 'D')]
    [InlineData("Le défragmenteur a terminé l'opération sur Données (e:)", 'e')]
    [InlineData("optimizer completed on (C:) and later (F:)", 'C')]
    public void The_drive_is_read_from_the_bracketed_letter_in_any_language(string message, char expected) =>
        Assert.Equal(expected, DriveOptimizationHistory.DriveOf(message));

    [Theory]
    [InlineData("")]
    [InlineData("No drive named here")]
    [InlineData("Volume C: finished")]
    [InlineData("Volume (CD:) finished")]
    public void Text_without_a_bracketed_letter_names_no_drive(string message) =>
        Assert.Null(DriveOptimizationHistory.DriveOf(message));

    [Fact]
    public void An_english_event_is_parsed_into_its_time_and_text()
    {
        var parsed = DriveOptimizationHistory.ParseEventXml(
            EventXml("2026-05-03T10:15:00.000000000Z", "The storage optimizer successfully completed retrim on System (C:)"));

        Assert.NotNull(parsed);
        Assert.Equal(new DateTime(2026, 5, 3, 10, 15, 0, DateTimeKind.Utc).ToLocalTime(), parsed!.Value.Time);
        Assert.Equal('C', DriveOptimizationHistory.DriveOf(parsed.Value.Text));
    }

    [Fact]
    public void A_german_event_is_parsed_into_its_time_and_text()
    {
        var parsed = DriveOptimizationHistory.ParseEventXml(
            EventXml("2026-05-04T08:00:00Z", "Der Speicheroptimierer hat Defragmentierung auf Daten (D:) erfolgreich abgeschlossen."));

        Assert.NotNull(parsed);
        Assert.Equal('D', DriveOptimizationHistory.DriveOf(parsed!.Value.Text));
    }

    [Theory]
    [InlineData("not xml at all")]
    [InlineData("<Event><System><EventID>258</EventID></System></Event>")]
    public void Broken_or_timeless_events_are_skipped(string xml) =>
        Assert.Null(DriveOptimizationHistory.ParseEventXml(xml));

    [Fact]
    public void The_newest_event_of_the_drive_wins_and_other_drives_are_ignored()
    {
        var records = new[]
        {
            EventXml("2026-05-01T10:00:00Z", "optimizer completed on System (C:)"),
            EventXml("2026-05-09T10:00:00Z", "Der Speicheroptimierer ... Daten (D:)"),
            EventXml("2026-05-05T10:00:00Z", "optimizer completed on System (c:)"),
        }.Select(x => DriveOptimizationHistory.ParseEventXml(x)!.Value).ToList();

        var c = DriveOptimizationHistory.Newest(records, 'C');
        var d = DriveOptimizationHistory.Newest(records, 'D');

        Assert.Equal(new DateTime(2026, 5, 5, 10, 0, 0, DateTimeKind.Utc).ToLocalTime(), c);
        Assert.Equal(new DateTime(2026, 5, 9, 10, 0, 0, DateTimeKind.Utc).ToLocalTime(), d);
        Assert.Null(DriveOptimizationHistory.Newest(records, 'E'));
    }

    [Fact]
    public void No_records_give_no_time() =>
        Assert.Null(DriveOptimizationHistory.Newest([], 'C'));

    [Fact]
    public void A_run_within_seven_days_is_recent_and_an_older_or_missing_one_is_not()
    {
        var now = new DateTime(2026, 6, 10, 12, 0, 0);

        Assert.True(DriveOptimizationHistory.IsRecent(now.AddDays(-6).AddHours(-23), now));
        Assert.True(DriveOptimizationHistory.IsRecent(now, now));
        Assert.False(DriveOptimizationHistory.IsRecent(now.AddDays(-7), now));
        Assert.False(DriveOptimizationHistory.IsRecent(now.AddDays(-30), now));
        Assert.False(DriveOptimizationHistory.IsRecent(null, now));
    }
}
