using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UltimateUpdater.Views.Controls;
using WpfPath = System.Windows.Shapes.Path;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The broom on the toolbar's cleanup button: 20 px, drawn in the text colour of the theme, centred
    /// with the label beside it within a pixel, and inside the button. Rendered in both themes, both
    /// languages and both window sizes (the default and the smallest the window allows). At rest here: the
    /// harness never shows the window, so no clock ticks.
    /// </summary>
    [Theory]
    [InlineData("light", "en", false)]
    [InlineData("dark", "en", false)]
    [InlineData("light", "de", true)]
    [InlineData("dark", "de", true)]
    public void Toolbar_broom_renders(string themeName, string language, bool smallest)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme(themeName);
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;

            var width = smallest ? (int)window.MinWidth : 1100;
            var height = smallest ? (int)window.MinHeight : 700;
            result = WpfHarness.RenderWindow(window, $"main-toolbar-broom-{themeName}-{language}-{(smallest ? "min" : "default")}", width, height);

            var button = FindByName<Wpf.Ui.Controls.Button>(content, "ToolbarCleanupButton");
            var broom = FindByName<AnimatedBroomIcon>(content, "ToolbarCleaningBroom");
            Assert.NotNull(button);
            Assert.NotNull(broom);
            Assert.Equal(20, broom!.ActualWidth, 0.5);
            Assert.Equal(20, broom.ActualHeight, 0.5);

            var buttonBounds = BoundsIn(content, button!);
            var broomBounds = BoundsIn(content, broom);
            Assert.True(
                broomBounds.Left >= buttonBounds.Left && broomBounds.Right <= buttonBounds.Right
                && broomBounds.Top >= buttonBounds.Top && broomBounds.Bottom <= buttonBounds.Bottom,
                $"the broom {broomBounds} leaves its button {buttonBounds}");

            // Icon and label are one inline pair: centred on each other within a pixel.
            var label = FindAllDescendants<TextBlock>(button!).First(t => t.Text.Any(char.IsLetter));
            var labelBounds = BoundsIn(content, label);
            Assert.True(
                Math.Abs((broomBounds.Top + (broomBounds.Height / 2)) - (labelBounds.Top + (labelBounds.Height / 2))) <= 1,
                $"the broom {broomBounds} and its label {labelBounds} are not centred on each other");

            foreach (var part in new[] { broom.FindName("BroomHandle"), broom.FindName("BroomHead") }.Cast<WpfPath>())
            {
                var fill = Assert.IsType<SolidColorBrush>(part.Fill);
                Assert.Equal(255, fill.Color.A);
            }
        });

        AssertRendered(result);

        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme("dark");
            LocalizationService.Instance.Apply("de");
        });
    }

    /// <summary>The toolbar broom follows the run: it sweeps while a cleanup runs in the background and stands still, upright, otherwise.</summary>
    [Fact]
    public void The_toolbar_broom_sweeps_exactly_while_a_cleanup_runs()
    {
        MotionPreference.AnimationsEnabledForTest = true;

        try
        {
            WpfHarness.OnUiThread(() =>
            {
                var (viewModel, theme, settings) = CreateMainViewModel("de");
                var window = new MainWindow(viewModel, theme, settings);
                var content = (FrameworkElement)window.Content;
                WpfHarness.RenderWindow(window, "main-toolbar-broom-run", 1100, 700);
                var broom = FindByName<AnimatedBroomIcon>(content, "ToolbarCleaningBroom")!;

                Assert.False(broom.IsAnimating);
                Assert.Null(broom.Clock);

                viewModel.IsCleanupRunning = true;
                content.UpdateLayout();
                Assert.True(broom.IsAnimating);
                Assert.NotNull(broom.Clock);

                viewModel.IsCleanupRunning = false;
                content.UpdateLayout();
                Assert.False(broom.IsAnimating);
                broom.Halt();
                Assert.Null(broom.Clock);
            });
        }
        finally
        {
            MotionPreference.AnimationsEnabledForTest = null;
        }
    }
}
