using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>Render checks for the uninstaller's per-row menu and the buttons that sit next to a row.</summary>
public partial class WindowLayoutTests
{
    /// <summary>The context menu of the first row of the window, built from the row template.</summary>
    private static ContextMenu FirstRowMenu(FrameworkElement content)
    {
        var list = FindByName<ListBox>(content, "RowList")!;
        var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        Assert.NotNull(item);
        var holder = FindAllDescendants<FrameworkElement>(item).First(element => element.ContextMenu is not null);
        return holder.ContextMenu!;
    }

    [Fact]
    public void Uninstaller_row_context_menu_has_its_four_entries()
    {
        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme("dark");

            var window = new UninstallerWindow(CreateUninstallerViewModel());
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "uninstaller-row-menu", (int)window.Width, (int)window.Height);

            var menu = FirstRowMenu(content);
            var entries = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(4, entries.Count);
        });
    }

    [Theory]
    [InlineData("de", "dark")]
    [InlineData("en", "light")]
    public void Uninstaller_window_shows_the_Windows_apps_button_on_a_locked_row(string language, string theme)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var window = new UninstallerWindow(CreateUninstallerViewModel());
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-locked-{theme}-{language}", (int)window.Width, (int)window.Height);

            var buttons = FindAllDescendants<FrameworkElement>(content)
                .Where(element => element.Name == "OpenWindowsAppsButton" && element.ActualWidth > 0 && element.ActualHeight > 0)
                .ToList();
            Assert.NotEmpty(buttons);
            foreach (var button in buttons)
            {
                var origin = button.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + button.ActualWidth <= content.ActualWidth + 0.5, "the button leaves the window");
                var info = FindAllDescendants<FrameworkElement>((FrameworkElement)button.Parent).First(element => element.Name == "InfoLine");
                var infoOrigin = info.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(infoOrigin.X + info.ActualWidth <= origin.X + 0.5, "the button overlaps the info line");
            }
        });

        AssertRendered(result);
    }
}
