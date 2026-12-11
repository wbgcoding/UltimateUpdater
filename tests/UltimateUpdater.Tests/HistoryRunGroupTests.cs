using System.Windows.Data;

namespace UltimateUpdater.Tests;

/// <summary>The history window's run groups: which entries share a run, which runs start open, and the flat fallback.</summary>
[Collection("UiLanguage")]
public class HistoryRunGroupTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly string _tempDir = Directory.CreateTempSubdirectory("uu-history-run-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static HistoryEntry Entry(string name, DateTimeOffset at, string? runId = null, bool success = true) => new()
    {
        Timestamp = at, SourceId = "winget", ItemId = name, Name = name,
        FromVersion = "1.0", ToVersion = "2.0", Success = success, Error = success ? null : "boom", RunId = runId,
    };

    private HistoryViewModel ViewModelFor(SettingsService? settings, params HistoryEntry[] entries)
    {
        var history = new HistoryService(
            new LoggingService(), Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".jsonl"));
        foreach (var entry in entries)
            history.Append(entry);

        return new HistoryViewModel(history, settings: settings);
    }

    private static IReadOnlyList<HistoryRowViewModel> Rows(params HistoryEntry[] entries) =>
        entries.Select(e => new HistoryRowViewModel(e)).ToList();

    [Fact]
    public void Groups_by_run_id()
    {
        // Entries of one run are far apart in time and interleaved with another run: only the id counts.
        var rows = Rows(
            Entry("a", Noon, "run-1"),
            Entry("b", Noon.AddHours(3), "run-2"),
            Entry("c", Noon.AddHours(6), "run-1"),
            Entry("d", Noon.AddHours(6), "run-2"));

        var runs = HistoryViewModel.BuildRuns(rows);

        Assert.Equal(2, runs.Count);
        Assert.Equal(["a", "c"], runs.Single(r => r.Rows.Any(x => x.Name == "a")).Rows.Select(x => x.Name));
        Assert.Equal(["b", "d"], runs.Single(r => r.Rows.Any(x => x.Name == "b")).Rows.Select(x => x.Name));
        Assert.All(rows, row => Assert.Contains(row, row.Run!.Rows));
        Assert.Equal(runs.OrderByDescending(r => r.Start), runs);
    }

    [Fact]
    public void Legacy_entries_group_by_time_gap()
    {
        var rows = Rows(
            Entry("a", Noon),
            Entry("b", Noon.AddMinutes(9)),           // within 10 minutes of the previous one
            Entry("c", Noon.AddMinutes(18)),          // within 10 minutes of b, so the chain holds
            Entry("d", Noon.AddMinutes(40)),          // a gap of 22 minutes: a new run
            Entry("e", Noon.AddDays(1)),              // another day
            Entry("f", Noon.AddDays(1).AddMinutes(2), "run-1")); // has an id: never joins the legacy chain

        var runs = HistoryViewModel.BuildRuns(rows);

        var byName = rows.ToDictionary(r => r.Name, r => r.Run);
        Assert.Same(byName["a"], byName["b"]);
        Assert.Same(byName["b"], byName["c"]);
        Assert.NotSame(byName["c"], byName["d"]);
        Assert.NotSame(byName["d"], byName["e"]);
        Assert.NotSame(byName["e"], byName["f"]);
        Assert.Equal(4, runs.Count);
    }

    [Fact]
    public void Failed_group_starts_expanded()
    {
        var rows = Rows(
            Entry("ok-1", Noon, "clean"),
            Entry("ok-2", Noon, "clean"),
            Entry("bad", Noon.AddHours(1), "broken", success: false),
            Entry("ok-3", Noon.AddHours(1), "broken"));

        HistoryViewModel.BuildRuns(rows);

        Assert.False(rows[0].Run!.IsExpanded);
        Assert.True(rows[2].Run!.IsExpanded);
        Assert.True(rows[2].Run!.HasFailure);
        Assert.Contains("1", rows[2].Run!.Header);
    }

    [Fact]
    public void The_view_is_grouped_by_run_and_the_toggle_gives_the_flat_list_back()
    {
        var viewModel = ViewModelFor(
            settings: null,
            Entry("a", Noon, "run-1"), Entry("b", Noon.AddHours(1), "run-2"), Entry("c", Noon.AddHours(2), "run-1"));

        Assert.True(viewModel.GroupRuns);
        Assert.Single(viewModel.EntriesView.GroupDescriptions);
        var groups = viewModel.EntriesView.Groups!.Cast<CollectionViewGroup>().ToList();
        Assert.Equal(2, groups.Count);
        Assert.Equal([1, 2], groups.Select(g => g.ItemCount)); // newest run first

        viewModel.GroupRuns = false;

        Assert.Empty(viewModel.EntriesView.GroupDescriptions);
        Assert.Equal(3, viewModel.EntriesView.Cast<object>().Count());
    }

    [Theory]
    [InlineData("de-DE", "Fr 21:02")]
    [InlineData("en-US", "Fri 9:02 PM")]
    public void A_recent_run_shows_the_weekday_and_the_time_in_the_culture(string culture, string expected)
    {
        var at = new DateTime(2026, 12, 11, 21, 2, 0);

        var text = HistoryRunGroup.FormatWhen(at, at.AddHours(1), new System.Globalization.CultureInfo(culture));

        // Some ICU versions write "Fr." or a narrow no-break space before PM: compare on the digits and the weekday stem.
        Assert.StartsWith(expected[..2], text);
        Assert.Contains(culture == "de-DE" ? "21:02" : "9:02", text);
    }

    [Fact]
    public void An_older_run_shows_the_full_date_and_time()
    {
        var at = new DateTime(2026, 12, 1, 21, 2, 0);

        var text = HistoryRunGroup.FormatWhen(at, at.AddDays(10), new System.Globalization.CultureInfo("de-DE"));

        Assert.Contains("21:02", text);
        Assert.Contains("01.12.2026", text);
    }

    [Fact]
    public void The_toggle_is_remembered_in_the_settings()
    {
        var settings = new SettingsService(new LoggingService(), Path.Combine(_tempDir, "settings.json"));
        Assert.True(settings.Current.Ui.HistoryGrouped);

        var viewModel = ViewModelFor(settings, Entry("a", Noon, "run-1"));
        viewModel.GroupRuns = false;

        Assert.False(settings.Current.Ui.HistoryGrouped);
        Assert.False(ViewModelFor(settings, Entry("a", Noon, "run-1")).GroupRuns);

        settings.Reset();
        Assert.True(settings.Current.Ui.HistoryGrouped);
    }
}
