using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// What is left of the cleanup ring's own motion: the closing flourish (the freed figure counting up), the
/// progress arc and the guard for a window closed before its catalogue arrived. The broom in the middle has
/// its own tests (<see cref="BroomMotionTests"/>). A rendered snapshot cannot prove that something MOVES, so
/// what is checked here is what IS provable: that stopping puts every animated property back on its own
/// value instead of freezing it mid-stroke, and that holding the run holds the clock.
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class CleanupRingAnimationTests : IDisposable
{
    /// <summary>The motion only runs with Windows animations on, which a build server often has off.</summary>
    public CleanupRingAnimationTests() => MotionPreference.AnimationsEnabledForTest = true;

    public void Dispose() => MotionPreference.AnimationsEnabledForTest = null;

    /// <summary>What the closing flourish animates: only the freed figure counts up.</summary>
    private static (DependencyObject Target, DependencyProperty Property, string Name)[] FinishProperties(CleanupWindow window) =>
    [
        (window, CleanupWindow.DisplayFreedProperty, "DisplayFreed"),
    ];

    /// <summary>
    /// The run ending is what plays the one closing flourish, not the dialog being closed on it, which a
    /// window re-opened onto a running cleanup would never see.
    /// </summary>
    [Fact]
    public void The_end_of_the_run_plays_the_closing_flourish()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();

            viewModel.FreedBytes = 1_234_567;
            viewModel.Phase = CleanupPhase.Finished;

            var finish = Field<Storyboard>(window, "_finish");
            Assert.NotNull(finish);

            // Part way through: the figure is on its way up rather than already at the result.
            finish.SeekAlignedToLastTick(window, TimeSpan.FromMilliseconds(200), TimeSeekOrigin.BeginTime);
            Assert.InRange(window.DisplayFreed, 1, 1_234_566);

            // Closing the dialog takes it off, and everything it touched is back on its own value, the
            // freed figure ending on the run's result.
            Call(window, "StopFinish");
            WpfClock.Tick();

            Assert.Null(Field<Storyboard>(window, "_finish"));
            WpfClock.AssertNothingAnimated(FinishProperties(window));
            Assert.Equal(1_234_567d, window.DisplayFreed);
            Assert.Equal(CleanupViewModel.FormatFreed(1_234_567), window.FreedNumber.Text);

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>
    /// A run can genuinely free nothing, a repair-only run ALWAYS does (repair reports 0 freed bytes), and
    /// so does a run stopped at once or one whose targets were already empty. The figure is written from a
    /// DependencyProperty callback and that property already holds 0, so nothing was raised and the 38px
    /// centre figure stayed at its empty XAML default. "+0 B" is a result; a blank ring is a bug.
    /// </summary>
    [Fact]
    public void A_run_that_freed_nothing_still_shows_a_figure_rather_than_an_empty_ring()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();

            // Opened onto a finished run that freed nothing: the starting value alone must already show.
            Assert.Equal(CleanupViewModel.FormatFreed(0), window.FreedNumber.Text);

            viewModel.FreedBytes = 0;
            viewModel.Phase = CleanupPhase.Finished;

            Call(window, "StopFinish");
            WpfClock.Tick();

            Assert.Equal(CleanupViewModel.FormatFreed(0), window.FreedNumber.Text);
            Assert.False(string.IsNullOrEmpty(window.FreedNumber.Text));

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>
    /// The finished figure is success green, except for a run stopped before it freed anything: that one would
    /// otherwise read as a success with "+0.0 B". A stopped run that freed something keeps the green.
    /// </summary>
    [Theory]
    [InlineData(true, 0, false)]
    [InlineData(true, 800_000, true)]
    [InlineData(false, 0, true)]
    public void The_finished_figure_drops_the_success_colour_for_a_run_stopped_with_nothing_freed(bool stopped, long freed, bool green)
    {
        WpfHarness.OnUiThread(() =>
        {
            // A theme left behind by an earlier test (high contrast maps both brushes to the same system
            // colour) would make the two colours equal; the light palette keeps them apart.
            WpfHarness.ApplyTheme(Wpf.Ui.Appearance.ApplicationTheme.Light);
            var (window, viewModel) = CreateCleaningWindow();

            viewModel.FreedBytes = freed;
            viewModel.WasStopped = stopped;
            viewModel.Phase = CleanupPhase.Finished;
            Call(window, "StopFinish");
            WpfClock.Tick();

            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            var success = ((SolidColorBrush)window.FindResource("SystemFillColorSuccessBrush")).Color;
            var neutral = ((SolidColorBrush)window.FindResource("TextFillColorPrimaryBrush")).Color;
            Assert.NotEqual(success, neutral);
            var shown = ((SolidColorBrush)window.FreedNumber.Foreground).Color;
            Assert.Equal(green ? success : neutral, shown);

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>A held run holds the closing flourish too.</summary>
    [Fact]
    public void The_closing_flourish_is_held_with_the_run()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();

            viewModel.FreedBytes = 900_000;
            viewModel.Phase = CleanupPhase.Finished;
            var finish = Field<Storyboard>(window, "_finish")!;
            WpfClock.Tick();
            Thread.Sleep(60);
            WpfClock.Tick();

            viewModel.IsPaused = true;

            Assert.True(WpfClock.TickUntil(() => finish.GetIsPaused(window)), "the closing flourish kept running");
            var held = window.DisplayFreed;

            Thread.Sleep(60);
            WpfClock.Tick();
            Assert.Equal(held, window.DisplayFreed);

            viewModel.IsPaused = false;
            WpfClock.Tick();

            Call(window, "StopFinish");
            WpfClock.Tick();
            window.CleaningBroom.Halt();
        });
    }

    /// <summary>The ring's fill has to track <see cref="CleanupWindow.DisplayPercent"/> exactly.</summary>
    [Fact]
    public void The_progress_geometry_still_follows_DisplayPercent()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, _) = CreateCleaningWindow();

            window.DisplayPercent = 40;
            var at40 = window.RingFill.Data!.ToString();

            window.DisplayPercent = 75;
            var at75 = window.RingFill.Data!.ToString();

            Assert.NotEqual(at40, at75);
            Assert.Equal(PercentToArcConverter.Arc(75, 105).ToString(), at75);

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>
    /// The window's <c>Loaded</c> handler awaits the catalogue and then starts a scan, and the window can
    /// close while that await is still pending. A user who closes the dialog then must get no scan started
    /// for a window nobody can see any more (which could also mean a delayed UAC prompt) and nothing moving.
    /// <c>OnCatalogReady</c> is the method the real <c>Loaded</c> handler calls once its one await completes;
    /// driven directly here so the guard is proven without racing a real background catalogue build.
    /// </summary>
    [Fact]
    public void A_window_closed_before_the_catalogue_is_ready_never_starts_a_scan_afterwards()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();
            window.CleaningBroom.Halt();
            viewModel.Phase = CleanupPhase.Choosing;
            Assert.False(viewModel.IsScanning);

            SetField(window, "_closed", true);
            Call(window, "OnCatalogReady");

            Assert.False(viewModel.IsScanning);
            Assert.Null(window.CleaningBroom.Clock);
        });
    }

    private static void SetField<T>(CleanupWindow window, string field, T value) =>
        typeof(CleanupWindow)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, value);

    private static (CleanupWindow Window, CleanupViewModel ViewModel) CreateCleaningWindow()
    {
        var logging = new LoggingService();
        var settings = new SettingsService(
            logging, Path.Combine(TestTempRun.Create("wu-ring-"), "settings.json"));
        var history = new CleanupHistoryService(
            logging, Path.Combine(TestTempRun.Create("wu-ring-history-"), "history.json"));

        var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings, history: history)
        {
            Phase = CleanupPhase.Cleaning,
        };
        WpfHarness.WaitForCleanupCatalog(viewModel);

        return (new CleanupWindow(viewModel), viewModel);
    }

    private static void Call(CleanupWindow window, string method) =>
        typeof(CleanupWindow)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null);

    private static T? Field<T>(CleanupWindow window, string field)
        where T : class =>
        typeof(CleanupWindow)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window) as T;
}
