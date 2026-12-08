using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// Opens the shared row menu for <paramref name="rowItem"/> without showing a popup: points the menu at the
    /// row, raises Opened (the handler tidies the menu) and returns the top-level entries that are visible.
    /// </summary>
    private static List<MenuItem> VisibleRowMenuEntries(ListBoxItem rowItem)
    {
        var menu = rowItem.ContextMenu;
        Assert.NotNull(menu);
        menu!.PlacementTarget = rowItem;
        Assert.True(menu.DataContext is UpdateRowViewModel, "the menu takes the row as its DataContext");

        // Never opened (an open ContextMenu is a real popup that flashes on the screen of whoever runs the tests):
        // a layout pass alone generates the items, which only then inherit the DataContext and resolve their bindings.
        menu.ApplyTemplate();
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
        return menu.Items.OfType<MenuItem>().Where(item => item.Visibility == Visibility.Visible).ToList();
    }

    /// <summary>The row menu keeps the frequent actions on top (at most seven entries) and the rest under "More", for a failed winget row with every retry variant and for an ordinary row.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Row_menu_top_level_has_at_most_seven_entries(string language)
    {
        App.ForceAttendedForTest = true;
        try
        {
            WpfHarness.OnUiThread(() =>
            {
                var (viewModel, theme, settings) = CreateMainViewModel(language);
                Populate(viewModel);

                var failed = new UpdateRowViewModel(Item("Vs.Community", "Visual Studio", "winget", UpdateCategory.Software, "17.1", "17.2"));
                failed.ApplyInstallStatus(new InstallItemStatus("winget", failed.Item.Id, 0, "failed", false, "failed")
                {
                    Detail = "Installer failed with exit code: 8006",
                });
                failed.ApplyEnrichment(null, null, projectUrl: "https://example.com/project");
                viewModel.Updates.Add(failed);

                var window = new MainWindow(viewModel, theme, settings);
                var content = (FrameworkElement)window.Content;
                WpfHarness.RenderWindow(window, $"main-row-menu-{language}", (int)window.MinWidth, (int)window.MinHeight);

                var items = VisualDescendants<ListBoxItem>(content).ToList();
                var failedItem = items.First(item => item.DataContext == failed);
                Assert.True(failed.ShowRetryInteractiveButton, "the fixture offers the interactive retry");

                var top = VisibleRowMenuEntries(failedItem);
                Assert.True(top.Count <= 7, $"failed row: {top.Count} top-level entries: {string.Join(" | ", top.Select(i => i.Header))}");
                Assert.Contains(top, i => Equals(i.Header, failed.MoreMenuHeader));

                var normalItem = items.First(item => item.DataContext is UpdateRowViewModel { Name: "eslint" });
                var normal = VisibleRowMenuEntries(normalItem);
                Assert.True(normal.Count <= 7, $"normal row: {normal.Count} top-level entries");
                Assert.Contains(normal, i => Equals(i.Header, failed.MoreMenuHeader));
            });
        }
        finally
        {
            App.ForceAttendedForTest = false;
        }
    }
}
