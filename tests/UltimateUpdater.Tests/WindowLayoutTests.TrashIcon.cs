using System.Windows;
using System.Windows.Media;
using UltimateUpdater.ViewModels.Uninstall;
using UltimateUpdater.Views.Controls;
using UltimateUpdater.Views.Uninstall;
using WpfPath = System.Windows.Shapes.Path;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The trash can on the toolbar's uninstaller button: 20 px, drawn in the text colour of the theme,
    /// centred with the label beside it within a pixel, and inside the button. Both themes, both languages,
    /// both window sizes. At rest here: the harness never shows the window, so no clock ticks.
    /// </summary>
    [Theory]
    [InlineData("light", "en", false)]
    [InlineData("dark", "en", false)]
    [InlineData("light", "de", true)]
    [InlineData("dark", "de", true)]
    public void Toolbar_trash_can_renders(string themeName, string language, bool smallest)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme(themeName);
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;

            var width = smallest ? (int)window.MinWidth : 1400;
            var height = smallest ? (int)window.MinHeight : 700;

            // The harness renders the content detached from the window, so the label is set the way the window would for this width.
            var (showUninstaller, _) = MainWindow.ToolbarLabelsShownAt(width);
            window.Toolbar.ToolbarUninstallerLabel.Text = showUninstaller ? viewModel.ToolbarUninstallerText : string.Empty;
            window.Toolbar.ToolbarUninstallerLabel.Visibility = showUninstaller ? Visibility.Visible : Visibility.Collapsed;
            result = WpfHarness.RenderWindow(window, $"main-toolbar-trash-{themeName}-{language}-{(smallest ? "min" : "default")}", width, height);

            var button = FindByName<Wpf.Ui.Controls.Button>(content, "ToolbarUninstallerButton");
            var trash = FindByName<AnimatedTrashIcon>(content, "ToolbarUninstallerIcon");
            Assert.NotNull(button);
            Assert.NotNull(trash);
            Assert.Equal(20, trash!.ActualWidth, 0.5);
            Assert.Equal(20, trash.ActualHeight, 0.5);

            var buttonBounds = BoundsIn(content, button!);
            var trashBounds = BoundsIn(content, trash);
            Assert.True(
                trashBounds.Left >= buttonBounds.Left && trashBounds.Right <= buttonBounds.Right
                && trashBounds.Top >= buttonBounds.Top && trashBounds.Bottom <= buttonBounds.Bottom,
                $"the can {trashBounds} leaves its button {buttonBounds}");

            if (showUninstaller)
            {
                var label = window.Toolbar.ToolbarUninstallerLabel;
                var labelBounds = BoundsIn(content, label);
                Assert.True(label.ActualWidth > 0, "the label is not shown");
                Assert.True(
                    Math.Abs((trashBounds.Top + (trashBounds.Height / 2)) - (labelBounds.Top + (labelBounds.Height / 2))) <= 1,
                    $"the can {trashBounds} and its label {labelBounds} are not centred on each other");
                Assert.True(labelBounds.Left >= trashBounds.Right, "the label overlaps the can");
            }

            foreach (var part in new[] { trash.FindName("TrashBody"), trash.FindName("TrashLid") }.Cast<WpfPath>())
            {
                Assert.NotNull(part.Data);
                Assert.False(part.Data.Bounds.IsEmpty);
                var fill = Assert.IsType<SolidColorBrush>(part.Fill);
                Assert.Equal(255, fill.Color.A);
            }

            // The lid sits above the body.
            var lid = (WpfPath)trash.FindName("TrashLid");
            var body = (WpfPath)trash.FindName("TrashBody");
            Assert.True(lid.Data.Bounds.Top < body.Data.Bounds.Top, "the lid is not above the body");
        });

        AssertRendered(result);

        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme("dark");
            LocalizationService.Instance.Apply("de");
        });
    }

    /// <summary>The progress window's header: a 24 px can left of the headline while the run goes (same visibility as the run bar), gone with the result, no name for a screen reader.</summary>
    [Theory]
    [InlineData("light", "en", false)]
    [InlineData("dark", "en", true)]
    [InlineData("light", "de", true)]
    [InlineData("dark", "de", false)]
    public void Uninstall_progress_header_shows_the_trash_can_only_while_running(string themeName, string language, bool narrow)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(themeName);

            var owner = CreateUninstallerViewModel();
            var rows = owner.AllRows.Where(row => row.Selectable && !row.IsRisky).Take(3).ToList();
            rows[0].State = UninstallRowState.Removed;
            rows[1].State = UninstallRowState.Waiting;
            rows[2].State = UninstallRowState.Waiting;
            owner.IsRunning = true;
            var progress = new UninstallProgressViewModel(owner, rows);

            var window = new UninstallProgressWindow(progress);
            var content = (FrameworkElement)window.Content;
            var width = narrow ? (int)window.MinWidth : (int)window.Width;
            var height = narrow ? (int)window.MinHeight : (int)window.Height;
            result = WpfHarness.RenderWindow(window, $"uninstall-progress-trash-{themeName}-{language}{(narrow ? "-narrow" : string.Empty)}", width, height);

            var trash = FindByName<AnimatedTrashIcon>(content, "HeaderTrash")!;
            var header = FindByName<FrameworkElement>(content, "HeaderLine")!;
            Assert.NotNull(trash);
            Assert.True(trash.IsAnimating, "the can does not follow the run");
            Assert.Equal(24, trash.ActualWidth, 0.5);
            Assert.Equal(24, trash.ActualHeight, 0.5);
            Assert.False(trash.Focusable);
            Assert.True(string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(trash)), "the decorative can has a name");

            var trashBounds = BoundsIn(content, trash);
            var headerBounds = BoundsIn(content, header);
            Assert.True(trashBounds.Right <= headerBounds.Left + 0.5, $"the can {trashBounds} is not left of the headline {headerBounds}");
            Assert.True(
                Math.Abs((trashBounds.Top + (trashBounds.Height / 2)) - (headerBounds.Top + (headerBounds.Height / 2))) <= 2,
                $"the can {trashBounds} and the headline {headerBounds} are not centred on each other");
            Assert.True(trashBounds.Left >= 0 && trashBounds.Right <= content.ActualWidth, "the can leaves the window");

            // The result: the can is gone and the headline moves back to the left edge.
            trash.Halt();
            owner.IsRunning = false;
            progress.Dispose();
        });

        AssertRendered(result);

        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme("dark");
            LocalizationService.Instance.Apply("de");
        });
    }

    /// <summary>The can follows the progress window's run and stands closed, with no clock, once the result shows.</summary>
    [Fact]
    public void The_progress_header_can_follows_the_run()
    {
        MotionPreference.AnimationsEnabledForTest = true;

        try
        {
            WpfHarness.OnUiThread(() =>
            {
                var owner = CreateUninstallerViewModel();
                var rows = owner.AllRows.Where(row => row.Selectable && !row.IsRisky).Take(2).ToList();
                var progress = new UninstallProgressViewModel(owner, rows);
                var window = new UninstallProgressWindow(progress);
                var content = (FrameworkElement)window.Content;
                WpfHarness.RenderWindow(window, "uninstall-progress-trash-run", (int)window.Width, (int)window.Height);
                var trash = FindByName<AnimatedTrashIcon>(content, "HeaderTrash")!;

                Assert.False(trash.IsAnimating);
                Assert.Null(trash.Clock);
                Assert.Equal(Visibility.Collapsed, trash.Visibility);

                owner.IsRunning = true;
                content.UpdateLayout();
                Assert.True(trash.IsAnimating);
                Assert.NotNull(trash.Clock);

                owner.IsRunning = false;
                content.UpdateLayout();
                Assert.False(trash.IsAnimating);
                trash.Halt();
                Assert.Null(trash.Clock);
                progress.Dispose();
            });
        }
        finally
        {
            MotionPreference.AnimationsEnabledForTest = null;
        }
    }
}
