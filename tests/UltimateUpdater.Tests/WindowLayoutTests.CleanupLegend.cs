using System.Windows;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>Each legend dot sits on the centre line of its word, and the whole legend lies inside the toolbar row.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Cleanup_legend_dots_are_centred_with_their_words(string language)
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

            var window = new CleanupWindow(viewModel) { DisplayPercent = 42 };
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"cleanup-legend-{language}", (int)window.MinWidth, 700);

            var toolbar = FindByName<FrameworkElement>(content, "CleanupToolbarRow")!;
            var legend = FindByName<FrameworkElement>(content, "CleanupLegend")!;
            var toolbarBounds = new Rect(toolbar.TransformToAncestor(content).Transform(new Point(0, 0)), new Size(toolbar.ActualWidth, toolbar.ActualHeight));
            var legendBounds = new Rect(legend.TransformToAncestor(content).Transform(new Point(0, 0)), new Size(legend.ActualWidth, legend.ActualHeight));
            Assert.True(legend.ActualWidth > 0, "the legend must be on screen");
            Assert.True(toolbarBounds.Contains(legendBounds), $"the legend {legendBounds} leaves the toolbar row {toolbarBounds}");

            foreach (var pair in new[] { "Safe", "Considered", "Risky" })
            {
                var dot = FindByName<FrameworkElement>(content, $"CleanupLegend{pair}Dot")!;
                var word = FindByName<FrameworkElement>(content, $"CleanupLegend{pair}Word")!;
                var dotCentre = dot.TransformToAncestor(content).Transform(new Point(0, 0)).Y + dot.ActualHeight / 2;
                var wordCentre = word.TransformToAncestor(content).Transform(new Point(0, 0)).Y + word.ActualHeight / 2;

                Assert.True(dot.ActualWidth > 0 && word.ActualWidth > 0, $"{pair}: dot and word must be on screen");
                Assert.True(Math.Abs(dotCentre - wordCentre) <= 1, $"{pair}: dot centre {dotCentre:F1} against word centre {wordCentre:F1}");
            }
        });

        AssertRendered(result);
    }
}
