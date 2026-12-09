using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The "Ignored" filter chip carries the right click menu that opens the ignore list, and a tooltip with the hint line.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Ignored_chip_offers_the_ignore_list(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"ignored-chip-menu-{language}", 1000, 700);

            var chip = FindByName<ToggleButton>(content, "FilterIgnoredChip");
            Assert.NotNull(chip);
            var menu = chip!.ContextMenu;
            Assert.NotNull(menu);
            // A closed context menu sits outside the visual tree and gets its data context only when it opens.
            menu!.DataContext = chip.DataContext;
            var item = Assert.IsType<MenuItem>(Assert.Single(menu.Items));
            Assert.Equal("ManageIgnoredMenuItem", item.Name);
            Assert.Equal(viewModel.Loc["ManageIgnored"], item.Header);
            Assert.Same(viewModel.ShowIgnoreListCommand, item.Command);
            Assert.IsType<StackPanel>(chip.ToolTip);
        });
    }
}
