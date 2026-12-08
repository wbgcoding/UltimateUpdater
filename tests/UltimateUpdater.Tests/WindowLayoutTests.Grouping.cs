using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The table header carries the two-state grouping toggle; with "by source" chosen the groups are the sources, one header each, and the toggle shows that choice.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Table_grouped_by_source_shows_one_group_per_source(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            viewModel.SetGroupByCommand.Execute("source");
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-group-by-source-{language}", 1100, 700);

            var byCategory = FindByName<RadioButton>(content, "GroupByCategoryButton");
            var bySource = FindByName<RadioButton>(content, "GroupBySourceButton");
            Assert.NotNull(byCategory);
            Assert.NotNull(bySource);
            Assert.True(byCategory!.ActualWidth > 0 && bySource!.ActualWidth > 0);
            Assert.False(byCategory.IsChecked);
            Assert.True(bySource!.IsChecked);
            Assert.Equal(LocalizationService.Instance["GroupBySource"], bySource.Content);
            Assert.Equal(LocalizationService.Instance["GroupByCategory"], byCategory.Content);

            var groups = viewModel.UpdatesView.Groups!.Cast<CollectionViewGroup>().ToList();
            Assert.True(groups.Count >= 4);
            Assert.Equal(groups.Count, groups.Select(g => (string)g.Name).Distinct().Count());
            Assert.Equal(groups.Count, FindAllByName<ToggleButton>(content, "GroupHeaderToggle").Count);
        });

        AssertRendered(result);
    }
}
