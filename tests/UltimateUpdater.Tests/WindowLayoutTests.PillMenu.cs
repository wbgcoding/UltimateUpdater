using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The source pill's right-click menu: filter, switch off or on, and (red pills only) copy the reason, each with a resolved caption. The menu is built by a layout pass, never opened, so no popup flashes on the host.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Pill_menu_lists_filter_switch_and_copy_for_a_failed_source(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-pill-menu-{language}", 1100, 700);

            var pills = FindAllByName<Border>(content, "PillBorder");
            var failed = Assert.Single(pills, p => p.DataContext is ProviderStatusViewModel { SourceId: "chocolatey" });
            var healthy = Assert.Single(pills, p => p.DataContext is ProviderStatusViewModel { SourceId: "winget" });

            var loc = LocalizationService.Instance;
            var failedMenu = BuildPillMenu(failed);
            Assert.Equal(
                [loc["PillFilter"], loc["PillRescan"], loc["PillDisable"], loc["PillCopyError"]],
                failedMenu.Select(item => item.Header?.ToString()).ToList());

            // A pill with nothing to copy offers no copy entry.
            var healthyMenu = BuildPillMenu(healthy);
            Assert.Equal([loc["PillFilter"], loc["PillRescan"], loc["PillDisable"]], healthyMenu.Select(item => item.Header?.ToString()).ToList());
            Assert.Equal(loc["PillDisableTooltip"], healthyMenu[2].ToolTip);

            // The entries drive the window's view model, with the pill's source as the parameter.
            Assert.Same(viewModel.FilterBySourceCommand, healthyMenu[0].Command);
            Assert.Equal("winget", healthyMenu[0].CommandParameter);
            Assert.Same(viewModel.RescanSourceCommand, healthyMenu[1].Command);
            Assert.Equal("winget", healthyMenu[1].CommandParameter);
            Assert.True(healthyMenu[1].IsEnabled);
            Assert.Same(viewModel.ToggleSourceCommand, healthyMenu[2].Command);
            Assert.Equal("winget", healthyMenu[2].CommandParameter);
        });

        AssertRendered(result);
    }

    /// <summary>The pill that is the active filter wears the accent border and says so to a screen reader.</summary>
    [Fact]
    public void Pill_that_is_the_active_filter_is_marked()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel("en");
            Populate(viewModel);
            viewModel.FilterBySourceCommand.Execute("winget");
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, "main-pill-filter-active", 1100, 700);

            var pills = FindAllByName<Border>(content, "PillBorder");
            var active = Assert.Single(pills, p => p.DataContext is ProviderStatusViewModel { SourceId: "winget" });
            var other = Assert.Single(pills, p => p.DataContext is ProviderStatusViewModel { SourceId: "npm" });
            Assert.NotEqual(other.BorderBrush, active.BorderBrush);
            Assert.Equal(LocalizationService.Instance["PillFilterOn"], System.Windows.Automation.AutomationProperties.GetItemStatus(active));
            Assert.Equal(string.Empty, System.Windows.Automation.AutomationProperties.GetItemStatus(other));

            var chip = FindByName<FrameworkElement>(content, "FilterSourceChip");
            Assert.NotNull(chip);
            Assert.Equal(Visibility.Visible, chip!.Visibility);
        });

        AssertRendered(result);
    }

    private static List<MenuItem> BuildPillMenu(Border pill)
    {
        var menu = pill.ContextMenu;
        Assert.NotNull(menu);
        menu!.PlacementTarget = pill;
        menu.ApplyTemplate();
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        return menu.Items.OfType<MenuItem>().Where(item => item.Visibility == Visibility.Visible).ToList();
    }
}
