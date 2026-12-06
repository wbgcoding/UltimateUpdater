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
}
