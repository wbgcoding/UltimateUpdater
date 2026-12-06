using System.Windows;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The undo bar after an ignore stays inside the window at its minimum width, even with a very long package name, and keeps the Undo button visible.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Undo_bar_fits_with_a_long_name(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            var row = viewModel.UpdatesView.Cast<UpdateRowViewModel>().First();
            viewModel.ShowUndoFor(viewModel.CaptureMarks([row]), new string('W', 120) + " 12.34.56.78 ignored.");

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-undo-{language}", (int)window.MinWidth, (int)window.MinHeight);

            var bar = FindByName<FrameworkElement>(content, "UndoBar");
            Assert.NotNull(bar);
            Assert.Equal(Visibility.Visible, bar!.Visibility);
            Assert.True(bar.ActualWidth > 0, "the bar has a size");

            var box = bar.TransformToAncestor(content).TransformBounds(new Rect(0, 0, bar.ActualWidth, bar.ActualHeight));
            Assert.True(box.Left >= 0 && box.Right <= content.ActualWidth, $"the bar lies at {box.Left:0}..{box.Right:0} px of {content.ActualWidth:0}");

            var button = FindByName<FrameworkElement>(content, "UndoButton");
            Assert.NotNull(button);
            var buttonBox = button!.TransformToAncestor(content).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            Assert.True(buttonBox.Right <= content.ActualWidth && buttonBox.Width > 20, "the Undo button is whole inside the window");
        });

        AssertRendered(result);
    }
}
