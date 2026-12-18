using System.Windows;
using UltimateUpdater.Views.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The search box and the two chips share one row at the window's minimum width, and the scope hint sits beside the Clean
    /// button while a ticked area is out of sight: in the longest language nothing is clipped, nothing overlaps, the hint stays in the window.
    /// </summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Cleanup_toolbar_with_search_wraps_without_clipping_in_german(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(
                new UltimateUpdater.Services.Cleanup.CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            // Something ticked that the search then hides, so the hint shows; a second filter shows nothing at all for the no-match text.
            viewModel.Items.First().IsSelected = true;
            viewModel.SearchText = "Thumbnail";
            viewModel.OnlyTicked = true;
            Assert.True(viewModel.HasHiddenTickedRows);

            var window = new CleanupWindow(viewModel) { DisplayPercent = 42 };
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"cleanup-filter-{language}", (int)window.MinWidth, 760);

            var row = FindByName<FrameworkElement>(content, "CleanupFilterRow")!;
            var rowBounds = BoundsIn(content, row);
            var rects = new List<(string Name, Rect Bounds)>();
            foreach (var name in new[] { "CleanupSearchBox", "CleanupOnlyTickedChip", "CleanupOnlyFoundChip", "CleanupToggleAllButton", "CleanupSortMenuButton" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0, $"{name} must be on screen");
                Assert.True(element.ActualWidth + element.Margin.Left + element.Margin.Right >= element.DesiredSize.Width - 0.5,
                    $"{name} is clipped: {element.ActualWidth:F1} of {element.DesiredSize.Width:F1}");
                var bounds = BoundsIn(content, element);
                Assert.True(rowBounds.Contains(bounds), $"{name} {bounds} leaves the filter row {rowBounds}");
                rects.Add((name, bounds));
            }

            for (var i = 0; i < rects.Count; i++)
            {
                for (var j = i + 1; j < rects.Count; j++)
                    Assert.False(rects[i].Bounds.IntersectsWith(rects[j].Bounds), $"{rects[i].Name} {rects[i].Bounds} overlaps {rects[j].Name} {rects[j].Bounds}");
            }

            // The expand/collapse toggle sits directly left of the sort button, same height.
            Assert.True(rects[3].Bounds.Right <= rects[4].Bounds.Left, "the toggle sits left of the sort button");
            Assert.Equal(rects[4].Bounds.Height, rects[3].Bounds.Height, 0.5);

            // The hint reads in full beside the Clean button, inside the window.
            var hint = FindByName<FrameworkElement>(content, "CleanupFilterScopeHint")!;
            Assert.True(hint.ActualWidth > 0, "the scope hint must be on screen");
            var hintBounds = BoundsIn(content, hint);
            var clean = FindByName<FrameworkElement>(content, "CleanButton")!;
            var cleanBounds = BoundsIn(content, clean);
            Assert.True(hintBounds.Right <= cleanBounds.Left, $"the hint {hintBounds} runs into the Clean button {cleanBounds}");
            Assert.True(hintBounds.Left >= 0 && hintBounds.Right <= content.ActualWidth, $"the hint {hintBounds} leaves the window ({content.ActualWidth})");
            Assert.True(hint.ActualHeight <= 2 * 20, $"the hint wraps onto more than two lines: {hint.ActualHeight:F1} high");
        });

        AssertRendered(result);
    }
}
