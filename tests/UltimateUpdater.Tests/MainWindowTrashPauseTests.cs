using System.Windows;

namespace UltimateUpdater.Tests;

/// <summary>
/// The toolbar uninstaller button's lid follows the run and pauses with its window, like the broom
/// (<see cref="MainWindowBroomPauseTests"/>): hidden or minimised stops the clock, restoring resumes it.
/// <c>ApplyWindowVisibility</c> is called directly, because a window never shown cannot raise a real state change.
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class MainWindowTrashPauseTests : IDisposable
{
    public MainWindowTrashPauseTests() => MotionPreference.AnimationsEnabledForTest = true;

    public void Dispose() => MotionPreference.AnimationsEnabledForTest = null;

    private static (MainViewModel ViewModel, AnimatedTrashIcon Trash) CreateWindow()
    {
        var (viewModel, theme, settings) = WindowLayoutTests.CreateMainViewModel("de");
        var window = new MainWindow(viewModel, theme, settings);
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        WpfHarness.RenderWindow(window, "main-trash-pause", 1100, 700);

        return (viewModel, WindowLayoutTests.FindByName<AnimatedTrashIcon>(content, "ToolbarUninstallerIcon")!);
    }

    [Fact]
    public void The_toolbar_lid_moves_exactly_while_an_uninstall_runs_and_pauses_with_a_hidden_window()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, trash) = CreateWindow();

            Assert.False(trash.IsAnimating);
            Assert.Null(trash.Clock);

            viewModel.IsUninstallRunning = true;
            var clock = trash.Clock;
            Assert.True(trash.IsAnimating);
            Assert.NotNull(clock);

            trash.ApplyWindowVisibility(true);
            Assert.True(WpfClock.TickUntil(() => (clock!.GetCurrentGlobalSpeed(trash) ?? 1) > 0), "the lid never started");

            trash.ApplyWindowVisibility(false);
            Assert.True(WpfClock.TickUntil(() => clock!.GetCurrentGlobalSpeed(trash) == 0), "the lid kept moving while hidden");

            trash.ApplyWindowVisibility(true);
            Assert.True(WpfClock.TickUntil(() => (clock!.GetCurrentGlobalSpeed(trash) ?? 0) > 0), "restoring the window never resumed the lid");

            viewModel.IsUninstallRunning = false;
            Assert.False(trash.IsAnimating);
            trash.Halt();
            Assert.Null(trash.Clock);
        });
    }

    /// <summary>The old opacity pulse is gone: the button's icon is the lid, and nothing sets an opacity on it.</summary>
    [Fact]
    public void The_toolbar_no_longer_pulses_its_icon()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, trash) = CreateWindow();

            viewModel.IsUninstallRunning = true;
            Assert.Equal(1d, trash.Opacity);
            Assert.Equal(1d, WpfClock.BaseValue(trash, UIElement.OpacityProperty));

            viewModel.IsUninstallRunning = false;
            trash.Halt();
        });
    }
}
