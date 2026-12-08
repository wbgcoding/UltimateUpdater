using System.Windows;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>A search that matches nothing empties the table; its empty state then carries a "Reset filters" button, and the button is gone again once the filters are lifted.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Empty_state_offers_reset_filters_when_a_filter_hides_everything(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            viewModel.SearchQuery = "no such package anywhere";
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-reset-filters-{language}", 1100, 700);

            var button = FindByName<FrameworkElement>(content, "ResetFiltersButton");
            Assert.NotNull(button);
            Assert.Equal(Visibility.Visible, button!.Visibility);
            Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0);
            Assert.Equal(LocalizationService.Instance["ResetFiltersButton"], ((Wpf.Ui.Controls.Button)button).Content);

            viewModel.ResetFiltersCommand.Execute(null);
            window.UpdateLayout();

            Assert.Equal(Visibility.Collapsed, button.Visibility);
        });

        AssertRendered(result);
    }
}
