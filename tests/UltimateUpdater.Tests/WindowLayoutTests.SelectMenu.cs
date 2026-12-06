using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The select-by-rule chevron sits beside the header's select-all box without touching it or the name column, and its menu offers the four entries.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Select_menu_button_fits_in_the_table_header(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-selectmenu-{language}", (int)window.MinWidth, (int)window.MinHeight);

            var box = FindByName<FrameworkElement>(content, "SelectAllCheckBox");
            var chevron = FindByName<FrameworkElement>(content, "SelectMenuButton");
            var name = FindByName<FrameworkElement>(content, "SortHeaderName");
            Assert.NotNull(box);
            Assert.NotNull(chevron);
            Assert.NotNull(name);

            Rect Bounds(FrameworkElement e) => e.TransformToAncestor(content).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            var checkBounds = Bounds(box!);
            var chevronBounds = Bounds(chevron!);
            var nameBounds = Bounds(name!);

            Assert.True(chevron!.ActualWidth > 10 && chevron.ActualHeight > 10, "the chevron has a size");
            Assert.True(chevronBounds.Left >= checkBounds.Right - 1, "the chevron lies right of the select-all box");
            Assert.True(chevronBounds.Right <= nameBounds.Left + 1, "the chevron does not reach into the name column");

            var menu = chevron.ContextMenu;
            Assert.NotNull(menu);
            Assert.Equal(4, menu!.Items.OfType<MenuItem>().Count());
        });

        AssertRendered(result);
    }
}
