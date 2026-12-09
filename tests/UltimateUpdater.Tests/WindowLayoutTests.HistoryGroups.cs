using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.History;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The grouped history: one header per run, the run with a failure open and the clean run folded, the
    /// header text from the group, and the toggle back to the flat list showing every row.
    /// </summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void History_window_grouped_by_run_renders_headers_and_folds_clean_runs(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            var at = new DateTimeOffset(2026, 7, 19, 10, 0, 0, TimeSpan.Zero);
            HistoryEntry Entry(string name, int minutes, string runId, bool success = true) => new()
            {
                Timestamp = at.AddMinutes(minutes), SourceId = "winget", ItemId = name, Name = name,
                FromVersion = "1.0", ToVersion = "2.0", Success = success, Error = success ? null : "Installation fehlgeschlagen.",
                RunId = runId,
            };

            var entries = new List<HistoryEntry>
            {
                Entry("Clean one", 0, "clean"), Entry("Clean two", 1, "clean"), Entry("Clean three", 2, "clean"),
                Entry("Mixed ok", 120, "mixed"), Entry("Mixed broken", 121, "mixed", success: false),
            };
            var viewModel = new HistoryViewModel(HistoryWith(entries));
            Assert.True(viewModel.GroupRuns);

            var window = new HistoryWindow(viewModel, new LoggingService());
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"history-grouped-{language}", 820, 520, expandGroups: false);

            var headers = FindAllByName<TextBlock>(content, "HistoryRunHeader");
            Assert.Equal(2, headers.Count);
            Assert.All(headers, h => Assert.False(string.IsNullOrWhiteSpace(h.Text)));
            Assert.Contains(headers, h => h.Text == viewModel.Runs.Single(r => r.HasFailure).Header);

            // The failed run is open (its two rows), the clean run is folded (none of its three).
            Assert.Equal(2, FindAllByName<Grid>(content, "HistoryRow").Count);
        });

        AssertRendered(result);
    }

    [Fact]
    public void History_window_flat_list_shows_every_row_without_headers()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            var at = new DateTimeOffset(2026, 7, 19, 10, 0, 0, TimeSpan.Zero);
            var entries = Enumerable.Range(0, 4).Select(i => new HistoryEntry
            {
                Timestamp = at.AddMinutes(i), SourceId = "winget", ItemId = $"App{i}", Name = $"App {i}",
                FromVersion = "1.0", ToVersion = "2.0", Success = true, RunId = i < 2 ? "one" : "two",
            }).ToList();
            var viewModel = new HistoryViewModel(HistoryWith(entries)) { GroupRuns = false };

            var window = new HistoryWindow(viewModel, new LoggingService());
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, "history-flat-en", 820, 520, expandGroups: false);

            Assert.Empty(FindAllByName<TextBlock>(content, "HistoryRunHeader"));
            Assert.Equal(4, FindAllByName<Grid>(content, "HistoryRow").Count);
        });

        AssertRendered(result);
    }
}
