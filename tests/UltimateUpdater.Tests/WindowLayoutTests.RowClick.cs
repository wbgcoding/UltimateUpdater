using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>A real left release on <paramref name="element"/>, the event the table's row handler listens to.</summary>
    private static void ReleaseLeft(UIElement element) =>
        element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseUpEvent,
            Source = element,
        });

    /// <summary>A click on a row's name ticks it and a second one unticks it; a click on the row's own button, or on a row that cannot be ticked, leaves the tick alone.</summary>
    [Fact]
    public void Main_table_row_click_toggles_the_tick_except_on_buttons()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel("en");
            Populate(viewModel);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "main-row-click-en", (int)window.Width, (int)window.Height);

            var items = VisualDescendants<ListBoxItem>(content).ToList();
            var plain = items.First(item => item.DataContext is UpdateRowViewModel { Name: "eslint" });
            var row = (UpdateRowViewModel)plain.DataContext;
            Assert.False(row.IsSelected);

            ReleaseLeft(VisualDescendants<TextBlock>(plain).First(text => text.Text == row.Name));
            Assert.True(row.IsSelected);
            ReleaseLeft(VisualDescendants<TextBlock>(plain).First(text => text.Text == row.Name));
            Assert.False(row.IsSelected);

            // The version link and the row's buttons keep their own click.
            foreach (var button in VisualDescendants<System.Windows.Controls.Primitives.ButtonBase>(plain).Where(b => b.IsVisible))
            {
                ReleaseLeft(button);
                Assert.False(row.IsSelected, $"a click on {button.GetType().Name} must not tick the row");
            }

            // A manual-only row cannot be ticked.
            var steam = items.First(item => item.DataContext is UpdateRowViewModel { Name: "Steam" });
            var steamRow = (UpdateRowViewModel)steam.DataContext;
            ReleaseLeft(VisualDescendants<TextBlock>(steam).First(text => text.Text == steamRow.Name));
            Assert.False(steamRow.IsSelected);
        });
    }
}
