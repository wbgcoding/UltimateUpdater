using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The consequence line of a ticked yellow row wraps inside its card in German at the minimum width
    /// instead of running past the right edge, and an unticked row shows no line at all.</summary>
    [Fact]
    public void Cleanup_consequence_line_wraps_inside_the_card_in_german()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            foreach (var item in viewModel.Items)
            {
                item.IsScanning = false;
                item.IsSelected = false;
            }

            var ticked = viewModel.Items.First(i => i.Target.RiskLevel == CleanupRiskLevel.Considered
                                                    && !string.IsNullOrWhiteSpace(i.ConsequenceText));
            ticked.IsSelected = true;

            var window = new CleanupWindow(viewModel) { DisplayPercent = 42 };
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, "cleanup-consequence-de", (int)window.MinWidth, 2400);

            // The category card holding the ticked row is shut by default, so open it and lay out again.
            var card = FindAllByName<Expander>(content, "GroupCard")
                .First(c => c.DataContext is CleanupGroupViewModel group && group.Items.Contains(ticked));
            card.IsExpanded = true;
            content.UpdateLayout();
            Thread.Sleep(400);
            content.UpdateLayout();

            var lines = FindAllByName<TextBlock>(content, "ConsequenceLine")
                .Where(l => l.ActualWidth > 0)
                .ToList();
            Assert.Single(lines);

            var line = lines[0];
            var right = line.TransformToAncestor(content).Transform(new Point(line.ActualWidth, 0)).X;
            Assert.True(right <= content.ActualWidth - 24, $"the consequence line ends at {right:F1}, past the window's content edge {content.ActualWidth:F1}");
            Assert.True(line.ActualHeight > 0);
            Assert.True(line.DesiredSize.Width <= line.ActualWidth + 1, "the consequence line is clipped");
        });

        AssertRendered(result);
    }
}
