using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The "..." button next to the selection summary shows while rows are ticked, stays whole inside the window at its minimum width and does not touch the install button; its menu offers ignore and the three snooze lengths.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Bulk_actions_button_fits_beside_the_selection_summary(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-bulk-{language}", (int)window.MinWidth, (int)window.MinHeight);

            Assert.True(viewModel.HasSelection, "the fixture ticks a row");
            var button = FindByName<FrameworkElement>(content, "BulkActionsButton");
            Assert.NotNull(button);
            Assert.Equal(Visibility.Visible, button!.Visibility);

            var box = button.TransformToAncestor(content).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            Assert.True(box.Left >= 0 && box.Right <= content.ActualWidth, $"the button lies at {box.Left:0}..{box.Right:0} px of {content.ActualWidth:0}");

            var install = VisualDescendants<Wpf.Ui.Controls.Button>(content)
                .First(b => ReferenceEquals(b.Command, viewModel.InstallSelectedCommand));
            var installBox = install.TransformToAncestor(content).TransformBounds(new Rect(0, 0, install.ActualWidth, install.ActualHeight));
            Assert.True(box.Right <= installBox.Left + 1 || box.Bottom <= installBox.Top + 1 || box.Top >= installBox.Bottom - 1,
                "the button must not overlap the install button");

            var menu = button.ContextMenu;
            Assert.NotNull(menu);
            var entries = menu!.Items.OfType<MenuItem>().ToList();
            Assert.Equal(4, entries.Count);
            Assert.Equal(3, entries[1].Items.Count);
        });

        AssertRendered(result);
    }
}
