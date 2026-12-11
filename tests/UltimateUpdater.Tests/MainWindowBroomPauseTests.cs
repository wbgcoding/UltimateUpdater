using System.Windows;

namespace UltimateUpdater.Tests;

/// <summary>
/// The toolbar cleanup button's broom used to keep animating at 30 fps forever while the window was
/// minimised or hidden behind another (e.g. close-to-tray). The broom now watches its own window; these tests
/// call <c>ApplyWindowVisibility</c> directly rather than through a real WindowState or IsVisible change,
/// which a window never Show()-n in a test cannot exercise faithfully.
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class MainWindowBroomPauseTests : IDisposable
{
    /// <summary>The broom only runs with Windows animations on, which a build server often has off.</summary>
    public MainWindowBroomPauseTests() => MotionPreference.AnimationsEnabledForTest = true;

    public void Dispose() => MotionPreference.AnimationsEnabledForTest = null;

    private static (MainWindow Window, MainViewModel ViewModel, AnimatedBroomIcon Broom) CreateWindow()
    {
        var (viewModel, theme, settings) = WindowLayoutTests.CreateMainViewModel("de");
        var window = new MainWindow(viewModel, theme, settings);
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();

        // The toolbar is only built once the window is laid out for real.
        WpfHarness.RenderWindow(window, "main-broom-pause", 1100, 700);

        var broom = WindowLayoutTests.FindByName<AnimatedBroomIcon>(content, "ToolbarCleaningBroom")!;
        return (window, viewModel, broom);
    }

    [Fact]
    public void Hiding_the_window_pauses_the_toolbar_broom_and_restoring_it_resumes()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (_, viewModel, broom) = CreateWindow();

            viewModel.IsCleanupRunning = true;
            var clock = broom.Clock;
            Assert.NotNull(clock);
            broom.ApplyWindowVisibility(true);
            Assert.True(WpfClock.TickUntil(() => (clock!.GetCurrentGlobalSpeed(broom) ?? 1) > 0), "the broom never started");

            broom.ApplyWindowVisibility(false);
            Assert.True(WpfClock.TickUntil(() => clock!.GetCurrentGlobalSpeed(broom) == 0), "the broom kept running while hidden");

            broom.ApplyWindowVisibility(true);
            Assert.True(
                WpfClock.TickUntil(() => (clock!.GetCurrentGlobalSpeed(broom) ?? 0) > 0),
                "restoring the window never resumed the broom");

            viewModel.IsCleanupRunning = false;
            broom.Halt();
        });
    }

    /// <summary>Pause in the cleanup window holds the toolbar broom too, and Resume lets it go on.</summary>
    [Fact]
    public void Pausing_the_cleanup_holds_the_toolbar_broom_and_resuming_releases_it()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (_, viewModel, broom) = CreateWindow();
            var cleanup = viewModel.EnsureCleanupViewModel();

            viewModel.IsCleanupRunning = true;
            broom.ApplyWindowVisibility(true);
            var clock = broom.Clock;
            Assert.NotNull(clock);
            Assert.False(broom.IsHeld);
            Assert.True(WpfClock.TickUntil(() => (clock!.GetCurrentGlobalSpeed(broom) ?? 1) > 0), "the broom never started");

            cleanup.IsPaused = true;
            Assert.True(viewModel.IsCleanupPaused);
            Assert.True(broom.IsHeld);
            Assert.True(WpfClock.TickUntil(() => clock!.GetCurrentGlobalSpeed(broom) == 0), "the broom kept running while the cleanup was paused");

            cleanup.IsPaused = false;
            Assert.False(viewModel.IsCleanupPaused);
            Assert.False(broom.IsHeld);
            Assert.True(
                WpfClock.TickUntil(() => (clock!.GetCurrentGlobalSpeed(broom) ?? 0) > 0),
                "resuming the cleanup never released the broom");

            viewModel.IsCleanupRunning = false;
            broom.Halt();
        });
    }

    /// <summary>The cleanup window is independent of the main window, so a clean can start while the main
    /// window is already hidden or minimised: the fresh clock must start paused, not run unseen.</summary>
    [Fact]
    public void A_broom_started_while_the_window_is_hidden_starts_paused_and_resumes_on_restore()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (_, viewModel, broom) = CreateWindow();

            // A window never shown counts as hidden, which is also what a main window started into the tray is.
            broom.ApplyWindowVisibility(false);
            viewModel.IsCleanupRunning = true;

            var clock = broom.Clock;
            Assert.NotNull(clock);
            Assert.True(WpfClock.TickUntil(() => clock!.GetCurrentGlobalSpeed(broom) == 0), "the broom ran while the window was hidden");

            broom.ApplyWindowVisibility(true);
            Assert.True(
                WpfClock.TickUntil(() => (clock!.GetCurrentGlobalSpeed(broom) ?? 0) > 0),
                "restoring the window never resumed the broom");

            viewModel.IsCleanupRunning = false;
            broom.Halt();
        });
    }
}
