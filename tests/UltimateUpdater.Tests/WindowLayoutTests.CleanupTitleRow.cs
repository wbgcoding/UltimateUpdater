using System.Windows;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The automation button on the left and the history button on the right share the title row at the
    /// window's minimum width, in the longest language: neither is clipped, they do not overlap.
    /// </summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Cleanup_window_title_row_fits_in_german_at_minimum_width(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(
                new UltimateUpdater.Services.Cleanup.CleanupService(logging), logging, settings)
            {
                OpenAutoCleanupSettings = () => { },
            };
            WpfHarness.WaitForCleanupCatalog(viewModel);
            viewModel.History.Add(new CleanupHistoryRowViewModel(new CleanupHistoryEntry
            {
                Timestamp = new DateTimeOffset(2026, 8, 7, 21, 40, 0, TimeSpan.Zero),
                FreedBytes = 300L * 1024 * 1024,
                Areas = [new CleanupHistoryArea { Id = "user-temp", TitleKey = "CleanupUserTemp", FreedBytes = 300L * 1024 * 1024 }],
            }));

            var window = new CleanupWindow(viewModel) { DisplayPercent = 42 };
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"cleanup-title-row-min-{language}", (int)window.MinWidth, 700);

            var row = FindByName<FrameworkElement>(content, "CleanupTitleRow");
            Assert.NotNull(row);
            var rowBounds = new Rect(row!.TransformToAncestor(content).Transform(new Point(0, 0)), new Size(row.ActualWidth, row.ActualHeight));

            var rects = new List<(string Name, Rect Bounds)>();
            foreach (var name in new[] { "CleanupAutomationButton", "CleanupExpandAllButton", "CleanupCollapseAllButton", "CleanupHistoryButton" })
            {
                var button = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(button);
                Assert.True(button!.ActualWidth > 0, $"{name} must be on screen");
                Assert.True(button.ActualWidth + button.Margin.Left + button.Margin.Right >= button.DesiredSize.Width - 0.5, $"{name} is clipped: {button.ActualWidth:F1} of {button.DesiredSize.Width:F1}");
                var bounds = new Rect(button.TransformToAncestor(content).Transform(new Point(0, 0)), new Size(button.ActualWidth, button.ActualHeight));
                Assert.True(rowBounds.Contains(bounds), $"{name} {bounds} leaves the title row {rowBounds}");
                rects.Add((name, bounds));
            }

            for (var i = 0; i < rects.Count; i++)
            {
                for (var j = i + 1; j < rects.Count; j++)
                    Assert.False(rects[i].Bounds.IntersectsWith(rects[j].Bounds), $"{rects[i].Name} overlaps {rects[j].Name}");
            }

            Assert.True(rects[0].Bounds.Right <= rects[1].Bounds.Left, "the automation button sits left of the expand and collapse buttons");
        });

        AssertRendered(result);
    }
}
