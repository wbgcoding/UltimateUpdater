using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The cleanup button's hint dot: a 6 px accent dot inside the top right of the button when a lot can be freed or the drive is nearly full, gone otherwise, in both themes and languages; the tooltip carries the hint line only with the dot.</summary>
    [Theory]
    [InlineData("en", "light")]
    [InlineData("en", "dark")]
    [InlineData("de", "light")]
    [InlineData("de", "dark")]
    public void The_cleanup_button_shows_a_small_dot_when_the_hint_is_on(string language, string themeName)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            theme.Apply(themeName);
            viewModel.SystemDriveReader = () => new MainViewModel.SystemDriveSpace("C:", 4L * 1024 * 1024 * 1024, 500L * 1024 * 1024 * 1024);
            viewModel.RefreshCleanupHint();

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-cleanup-dot-{language}-{themeName}", 1100, 700);

            var button = FindByName<Wpf.Ui.Controls.Button>(content, "ToolbarCleanupButton");
            var dot = FindByName<Ellipse>(content, "ToolbarCleanupDot");
            Assert.NotNull(button);
            Assert.NotNull(dot);
            Assert.Equal(Visibility.Visible, dot!.Visibility);
            Assert.Equal(6, dot.ActualWidth);
            Assert.False(dot.IsHitTestVisible);

            // Inside the button's top right quarter, not on the label.
            // The dot is the button's sibling in one grid (so it never changes the button's size): both are measured there.
            var host = (FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(button!);
            Assert.Same(host, System.Windows.Media.VisualTreeHelper.GetParent(dot));
            var box = dot.TransformToAncestor(host).TransformBounds(new Rect(0, 0, dot.ActualWidth, dot.ActualHeight));
            var buttonBox = button!.TransformToAncestor(host).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            Assert.True(box.Right <= buttonBox.Right && box.Left > buttonBox.Left + button.ActualWidth * 0.75, $"dot {box} in button {button.ActualWidth}x{button.ActualHeight}");
            Assert.True(box.Top >= buttonBox.Top && box.Bottom < buttonBox.Top + button.ActualHeight * 0.4, $"dot {box} in button {button.ActualWidth}x{button.ActualHeight}");

            var tip = Assert.IsType<string>(button.ToolTip);
            Assert.EndsWith("\n" + viewModel.CleanupHintTooltipText, tip);
        });

        AssertRendered(result);
    }

    [Fact]
    public void The_cleanup_button_has_no_dot_without_a_hint()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel("en");
            viewModel.SystemDriveReader = () => new MainViewModel.SystemDriveSpace("C:", 300L * 1024 * 1024 * 1024, 500L * 1024 * 1024 * 1024);
            viewModel.RefreshCleanupHint();

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "main-cleanup-no-dot-en", 1100, 700);

            var dot = FindByName<Ellipse>(content, "ToolbarCleanupDot");
            Assert.NotNull(dot);
            Assert.Equal(Visibility.Collapsed, dot!.Visibility);

            var button = FindByName<Wpf.Ui.Controls.Button>(content, "ToolbarCleanupButton");
            var tip = Assert.IsType<string>(button!.ToolTip);
            Assert.DoesNotContain("\n", tip);
        });
    }
}
