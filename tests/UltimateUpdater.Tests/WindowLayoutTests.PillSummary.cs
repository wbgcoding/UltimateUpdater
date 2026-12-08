using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>Thirty sources with one red: the footer shows one summary pill plus the red pill, and a click on the summary lists every source plus "Fewer".</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Footer_folds_thirty_sources_into_one_summary_pill(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            viewModel.ProviderStatuses.Clear();
            for (var i = 1; i <= 30; i++)
                AddStatus(viewModel, $"mock-source-{i:00}", i == 7 ? ProviderScanState.Error : ProviderScanState.Done, 0,
                    i == 7 ? "mock failure" : null);

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-pill-summary-{language}", 1100, 700);

            var loc = LocalizationService.Instance;
            var summary = Assert.Single(FindAllByName<Border>(content, "PillsSummaryBorder"));
            Assert.Equal(Visibility.Visible, summary.Visibility);
            Assert.True(summary.ActualWidth > 0 && summary.ActualHeight > 0);
            Assert.Equal(string.Format(loc["PillsSummaryProblems"], 30, 1), viewModel.PillsSummary.Text);
            Assert.Equal(loc["PillsExpandTooltip"], summary.ToolTip);

            var single = FindAllByName<Border>(content, "PillBorder").Where(p => p.Visibility == Visibility.Visible).ToList();
            var red = Assert.Single(single);
            Assert.Equal("mock-source-07", ((ProviderStatusViewModel)red.DataContext).SourceId);

            // The click is the command behind the summary's mouse binding.
            var binding = summary.InputBindings.OfType<System.Windows.Input.MouseBinding>().Single();
            Assert.Same(viewModel.TogglePillsCommand, binding.Command);
            viewModel.TogglePillsCommand.Execute(null);
            window.UpdateLayout();

            Assert.Equal(loc["PillsCollapse"], viewModel.PillsSummary.Text);
            Assert.Equal(30, FindAllByName<Border>(content, "PillBorder").Count(p => p.Visibility == Visibility.Visible));
            Assert.Equal(Visibility.Visible, summary.Visibility);
        });

        AssertRendered(result);
    }
}
