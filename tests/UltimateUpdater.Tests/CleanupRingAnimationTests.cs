using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Views.Controls;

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

    /// <summary>What the closing sequence animates: its one progress value, from which the count-up, the ring colour and the check mark derive.</summary>
    private static (DependencyObject Target, DependencyProperty Property, string Name)[] FinishProperties(CleanupWindow window) =>
    [
        (window, CleanupWindow.FinishProgressProperty, "FinishProgress"),
    ];

    /// <summary>
    /// The run ending is what plays the one closing flourish, not the dialog being closed on it, which a
    /// window re-opened onto a running cleanup would never see.
    /// </summary>
    [Fact]
    public void The_end_of_the_run_plays_the_closing_flourish_once_the_ring_has_reached_its_end()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();
            window.Ring.DrivenByRendering = false;

            viewModel.FreedBytes = 1_234_567;
            viewModel.CleanPercent = 100;
            viewModel.Phase = CleanupPhase.Finished;

            // The ring is still on its way: nothing counts up yet, the sequence waits.
            Assert.Null(Field<Storyboard>(window, "_finish"));
            Assert.True(Field<bool>(window, "_finishPending"));
            Assert.Equal(0, window.FinishProgress);

            Arrive(window);
            var finish = Field<Storyboard>(window, "_finish");
            Assert.NotNull(finish);
            Assert.False(Field<bool>(window, "_finishPending"));

            // Part way through: the figure is on its way up rather than already at the result.
            finish.SeekAlignedToLastTick(window, TimeSpan.FromMilliseconds(300), TimeSeekOrigin.BeginTime);
            Assert.InRange(window.DisplayFreed, 1, 1_234_566);

            // Taking it off leaves the finished picture: figure at the result, ring green, check drawn.
            Call(window, "StopFinish");
            WpfClock.Tick();

            Assert.Null(Field<Storyboard>(window, "_finish"));
            WpfClock.AssertNothingAnimated(FinishProperties(window));
            Assert.Equal(1d, window.FinishProgress);
            Assert.Equal(1_234_567d, window.DisplayFreed);
            Assert.Equal(CleanupViewModel.FormatFreed(1_234_567), window.FreedNumber.Text);
            Assert.Equal(1d, window.Ring.Completion);
            Assert.Equal(1d, window.FinishedCheck.Progress);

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

            window.Ring.DrivenByRendering = false;
            viewModel.FreedBytes = 900_000;
            viewModel.CleanPercent = 100;
            viewModel.Phase = CleanupPhase.Finished;
            Arrive(window);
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

    /// <summary>The ring's value is what <see cref="CleanupWindow.DisplayPercent"/> sets and reads.</summary>
    [Fact]
    public void DisplayPercent_puts_the_ring_on_that_value_at_once()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, _) = CreateCleaningWindow();

            window.DisplayPercent = 40;
            Assert.Equal(40, window.Ring.Value);

            window.DisplayPercent = 75;
            Assert.Equal(75, window.Ring.Value);
            Assert.Equal(75, window.DisplayPercent);

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>
    /// A second run while the first one's closing sequence is still under way: the sequence is taken off, the
    /// finished picture is reset and the ring starts over from empty without its arc ever gliding backwards
    /// (the old arc fades out first, the value drops only while nothing shows).
    /// </summary>
    [Fact]
    public void A_run_started_mid_finish_takes_the_finish_off_and_restarts_the_ring_without_a_backwards_glide()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();
            window.Ring.DrivenByRendering = false;

            viewModel.FreedBytes = 500_000;
            viewModel.CleanPercent = 100;
            viewModel.Phase = CleanupPhase.Finished;
            Arrive(window);
            Assert.NotNull(Field<Storyboard>(window, "_finish"));

            // Second run starts: the sequence goes, the picture resets.
            viewModel.CleanPercent = 0;
            viewModel.Phase = CleanupPhase.Cleaning;
            Assert.Null(Field<Storyboard>(window, "_finish"));
            Assert.False(Field<bool>(window, "_finishPending"));
            Assert.Equal(0d, window.FinishProgress);
            Assert.Equal(0d, window.Ring.Completion);
            Assert.Equal(0d, window.FinishedCheck.Progress);

            // The arc fades out where it stands, then empties unseen.
            Assert.True(window.Ring.Value > 90);
            var previous = window.Ring.Value;
            for (var i = 0; i < 60; i++)
            {
                window.Ring.Advance(0.016);
                if (window.Ring.Value < previous)
                    Assert.Equal(0d, window.Ring.ArcOpacity);

                previous = window.Ring.Value;
            }

            Assert.Equal(0d, window.Ring.Value);
            Assert.Equal(1d, window.Ring.ArcOpacity);

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>The dialog closing mid-sequence stops everything: no storyboard, no pending start, no clock on the ring, and a finished run settles on its end picture.</summary>
    [Fact]
    public void Closing_mid_finish_stops_the_sequence_and_the_ring_clock()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();
            window.Ring.DrivenByRendering = false;

            viewModel.FreedBytes = 700_000;
            viewModel.CleanPercent = 100;
            viewModel.Phase = CleanupPhase.Finished;
            Arrive(window);
            Assert.NotNull(Field<Storyboard>(window, "_finish"));

            Call(window, "StopMotion");
            WpfClock.Tick();

            Assert.Null(Field<Storyboard>(window, "_finish"));
            Assert.False(Field<bool>(window, "_finishPending"));
            Assert.False(window.Ring.IsMoving);
            WpfClock.AssertNothingAnimated(FinishProperties(window));
            Assert.Equal(1d, window.FinishProgress);

            // A run that ends after the window closed (the view model outlives it) starts nothing.
            window.CleaningBroom.Halt();
        });
    }

    /// <summary>Windows animations off: the ring stands on its target at once, no shimmer, no storyboard, the finished picture is simply there.</summary>
    [Fact]
    public void Reduced_motion_snaps_the_ring_and_skips_the_closing_sequence()
    {
        WpfHarness.OnUiThread(() =>
        {
            MotionPreference.AnimationsEnabledForTest = false;
            var (window, viewModel) = CreateCleaningWindow();

            viewModel.CleanPercent = 60;
            Assert.Equal(60, window.Ring.Value);
            Assert.False(window.Ring.IsMoving);

            viewModel.CleanPercent = 0;
            Assert.True(window.Ring.IsIndeterminate);
            Assert.Equal(0d, window.Ring.ShimmerLevel);
            window.Ring.Advance(0.5);
            Assert.Equal(0d, window.Ring.ShimmerLevel);

            viewModel.FreedBytes = 800_000;
            viewModel.CleanPercent = 100;
            viewModel.Phase = CleanupPhase.Finished;

            Assert.Null(Field<Storyboard>(window, "_finish"));
            Assert.Equal(100, window.Ring.Value);
            Assert.Equal(1d, window.FinishProgress);
            Assert.Equal(1d, window.Ring.Completion);
            Assert.Equal(1d, window.FinishedCheck.Progress);
            Assert.Equal(CleanupViewModel.FormatFreed(800_000), window.FreedNumber.Text);

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>A run the user stopped half way shows where it got to, not a full ring, and no check mark.</summary>
    [Fact]
    public void A_stopped_run_shows_its_progress_and_no_check_mark()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();
            window.Ring.DrivenByRendering = false;

            viewModel.CleanPercent = 45;
            viewModel.FreedBytes = 300_000;
            viewModel.WasStopped = true;
            viewModel.Phase = CleanupPhase.Finished;

            Assert.Equal(45, viewModel.RingPercent);
            Assert.Equal(45, window.Ring.Target);

            Call(window, "StopFinish");
            Assert.Equal(0d, window.FinishedCheck.Progress);

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>The follower never overshoots, never goes backwards towards a higher target and arrives; the shimmer runs only while the ring has no percentage.</summary>
    [Fact]
    public void The_ring_follows_smoothly_and_shimmers_only_without_a_percentage()
    {
        WpfHarness.OnUiThread(() =>
        {
            var ring = new CleanupRing { DrivenByRendering = false };

            ring.Target = 100;
            var previous = 0d;
            var biggestStep = 0d;
            for (var i = 0; i < 400 && !ring.HasArrived; i++)
            {
                ring.Advance(0.016);
                Assert.InRange(ring.Value, previous, 100);
                biggestStep = Math.Max(biggestStep, ring.Value - previous);
                previous = ring.Value;
            }

            Assert.True(ring.HasArrived);

            // Even a jump from empty to full sweeps, never whips: at most about half a turn per second.
            Assert.True(biggestStep <= 140 * 0.016 + 0.001, $"largest step {biggestStep}");

            ring.IsIndeterminate = true;
            ring.Advance(0.2);
            Assert.True(ring.ShimmerLevel > 0);

            ring.IsIndeterminate = false;
            for (var i = 0; i < 40; i++)
                ring.Advance(0.016);

            Assert.Equal(0d, ring.ShimmerLevel);
            Assert.False(ring.IsMoving);
        });
    }

    /// <summary>The check mark draws along its stroke: nothing at 0, the short leg first, the whole tick at 1.</summary>
    [Fact]
    public void The_check_mark_draws_its_short_leg_first()
    {
        Assert.Empty(DrawnCheck.PointsAt(0, 36));
        Assert.Equal(2, DrawnCheck.PointsAt(0.2, 36).Count);
        Assert.Equal(3, DrawnCheck.PointsAt(0.8, 36).Count);

        var whole = DrawnCheck.PointsAt(1, 36);
        Assert.Equal(3, whole.Count);
        Assert.Equal(30, whole[2].X, 3);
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

    /// <summary>
    /// The centre is never empty: after the run ends the ring still sweeps up to its end, and for that time the
    /// broom scene and a percentage that follows the ring's own drawn value stay up. They crossfade out only
    /// once the closing sequence begins, as the freed figure fades in.
    /// </summary>
    [Fact]
    public void The_running_centre_stays_up_while_the_ring_catches_up_and_gives_way_when_the_finish_begins()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();
            window.Ring.DrivenByRendering = false;
            viewModel.CleanPercent = 40;
            window.Ring.Snap(40);

            Assert.Equal(Visibility.Visible, window.RunCenter.Visibility);
            Assert.Equal(PercentFormat.Format(40), window.RunPercent.Text);

            // The run ends: the ring is still at 40 and on its way to 100.
            viewModel.FreedBytes = 3_300_000_000;
            viewModel.CleanPercent = 100;
            viewModel.Phase = CleanupPhase.Finished;

            Assert.True(Field<bool>(window, "_finishPending"));
            Assert.Equal(Visibility.Visible, window.RunCenter.Visibility);
            Assert.Equal(1d, window.RunCenter.Opacity);
            Assert.Equal(0d, window.FinishedStack.Opacity);
            Assert.Equal(PercentFormat.Format(40), window.RunPercent.Text);

            // The percentage climbs with the ring (never ahead of it), the centre stays up the whole way.
            var previous = window.Ring.ShownValue;
            var steps = 0;
            for (; steps < 600 && !window.Ring.HasArrived; steps++)
            {
                window.Ring.Advance(0.016);
                Assert.Equal(PercentFormat.Format(window.Ring.ShownValue), window.RunPercent.Text);
                Assert.InRange(window.Ring.ShownValue, previous, 100);
                previous = window.Ring.ShownValue;
                if (!window.Ring.HasArrived)
                {
                    Assert.Equal(Visibility.Visible, window.RunCenter.Visibility);
                    Assert.Equal(1d, window.RunCenter.Opacity);
                    Assert.Equal(0d, window.FinishedStack.Opacity);
                }
            }

            Assert.True(steps > 10, "the ring should have taken a visible time to catch up");
            Assert.Equal(PercentFormat.Format(100), window.RunPercent.Text);

            // The ring has arrived and the finish has begun: broom and percentage give way to the figure.
            var finish = Field<Storyboard>(window, "_finish");
            Assert.NotNull(finish);
            finish.SeekAlignedToLastTick(window, TimeSpan.FromMilliseconds(60), TimeSeekOrigin.BeginTime);
            Assert.Equal(Visibility.Visible, window.RunCenter.Visibility);
            Assert.InRange(window.RunCenter.Opacity, 0.01, 0.99);

            finish.SeekAlignedToLastTick(window, TimeSpan.FromMilliseconds(400), TimeSeekOrigin.BeginTime);
            Assert.True(window.FinishedStack.Opacity > 0.99);
            Assert.Equal(Visibility.Collapsed, window.RunCenter.Visibility);

            Call(window, "StopFinish");
            window.CleaningBroom.Halt();
        });
    }

    /// <summary>The percentage is the ring's, not the run's: with no percentage yet (the shimmer) it stays out instead of reading a false 0%.</summary>
    [Fact]
    public void The_running_percentage_stays_out_while_the_run_has_no_percentage()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, viewModel) = CreateCleaningWindow();
            window.Ring.DrivenByRendering = false;
            viewModel.CleanPercent = 0;
            window.Ring.Snap(0);
            window.Ring.IsIndeterminate = true;
            Call(window, "ShowRunPercent");
            Assert.Equal(0d, window.RunPercent.Opacity);

            window.Ring.IsIndeterminate = false;
            viewModel.CleanPercent = 30;
            window.Ring.Snap(30);
            Assert.Equal(1d, window.RunPercent.Opacity);
            Assert.Equal(PercentFormat.Format(30), window.RunPercent.Text);

            window.CleaningBroom.Halt();
        });
    }

    /// <summary>Runs the ring's clock by hand until it has reached its end, which is what starts a pending finish.</summary>
    private static void Arrive(CleanupWindow window)
    {
        for (var i = 0; i < 600 && !window.Ring.HasArrived; i++)
            window.Ring.Advance(0.016);

        Assert.True(window.Ring.HasArrived);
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

    private static T? Field<T>(CleanupWindow window, string field) =>
        (T?)typeof(CleanupWindow)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window);
}
