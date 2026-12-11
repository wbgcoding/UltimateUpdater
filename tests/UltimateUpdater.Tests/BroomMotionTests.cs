using System.Windows;
using System.Windows.Media.Animation;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The broom's motion. A rendered snapshot cannot prove that something MOVES, so what is checked is what IS
/// provable: that every part really is animated (a storyboard target WPF quietly ignores is the classic way
/// half an animation ends up standing still), that a halt puts each property back on its own value instead of
/// freezing it mid-stroke, that a settle ends at rest, that a held run or a hidden window holds the clock
/// without either undoing the other, and the hard limits of the design (only the head rotates, at most 8
/// degrees; dust at most 0.6 opaque; a stroke of at least 2.4 s; a 600 ms settle). How it looks is a design
/// decision, not something a test can arbitrate.
///
/// A standalone icon is not in any window, so it counts as visible; the one in the cleanup window needs
/// <c>ApplyWindowVisibility(true)</c> first, because that window is never shown.
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class BroomMotionTests : IDisposable
{
    public BroomMotionTests() => MotionPreference.AnimationsEnabledForTest = true;

    public void Dispose() => MotionPreference.AnimationsEnabledForTest = null;

    private static AnimatedBroomIcon RunningBroom()
    {
        var broom = new AnimatedBroomIcon { IsAnimating = true };
        Assert.NotNull(broom.Clock);
        return broom;
    }

    private static List<object?> Values(AnimatedBroomIcon broom) =>
        broom.AnimatedParts.Select(p => (object?)p.Target.GetValue(p.Property)).ToList();

    private static void SeekTo(AnimatedBroomIcon broom, double milliseconds) =>
        broom.Clock!.SeekAlignedToLastTick(broom, TimeSpan.FromMilliseconds(milliseconds), TimeSeekOrigin.BeginTime);

    [Fact]
    public void Every_part_of_the_broom_really_moves()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = RunningBroom();

            // Times chosen so each dust dot is at its peak once (the dots peak at 1100, 1250 and 1400 ms).
            var moved = new HashSet<string>();
            foreach (var at in new[] { 300, 900, 1100, 1250, 1400, 1800, 2400, 3000 })
            {
                SeekTo(broom, at);
                foreach (var (target, property, name) in broom.AnimatedParts)
                {
                    if (!Equals(target.GetValue(property), WpfClock.BaseValue(target, property)))
                        moved.Add(name);
                }
            }

            var stuck = broom.AnimatedParts.Select(p => p.Name).Where(name => !moved.Contains(name)).ToList();
            Assert.True(stuck.Count == 0, $"never moved during a whole stroke: {string.Join(", ", stuck)}");

            broom.Halt();
            WpfClock.Tick();
        });
    }

    [Fact]
    public void Halting_the_broom_leaves_no_animated_value_behind()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = RunningBroom();

            // Mid-stroke, so there is genuinely something to leave behind.
            SeekTo(broom, 1100);
            Assert.NotEqual(0d, broom.HeadTilt.Angle);

            broom.Halt();
            WpfClock.Tick();

            Assert.Null(broom.Clock);
            WpfClock.AssertNothingAnimated(broom.AnimatedParts);
        });
    }

    [Fact]
    public void The_end_of_a_run_settles_the_broom_upright_in_600_ms()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = RunningBroom();
            SeekTo(broom, 1100);
            var tiltBefore = broom.HeadTilt.Angle;
            Assert.NotEqual(0d, tiltBefore);

            broom.IsAnimating = false;

            Assert.True(broom.IsSettling);
            var settle = broom.Clock!;
            Assert.All(settle.Children, child =>
            {
                var animation = Assert.IsType<DoubleAnimation>(child);
                Assert.Equal(TimeSpan.FromMilliseconds(AnimatedBroomIcon.SettleMs), animation.Duration.TimeSpan);
                Assert.Equal(0d, animation.To);
            });
            Assert.Equal(60, Timeline.GetDesiredFrameRate(settle));

            // Half way: on its way, neither where it was nor at rest. Then it is done and nothing is left animated.
            settle.SeekAlignedToLastTick(broom, TimeSpan.FromMilliseconds(250), TimeSeekOrigin.BeginTime);
            Assert.InRange(Math.Abs(broom.HeadTilt.Angle), 0.001, Math.Abs(tiltBefore) - 0.001);

            settle.SeekAlignedToLastTick(broom, TimeSpan.FromMilliseconds(AnimatedBroomIcon.SettleMs + 50), TimeSeekOrigin.BeginTime);
            Assert.True(WpfClock.TickUntil(() => broom.Clock is null), "the settle never finished");
            Assert.False(broom.IsSettling);
            WpfClock.AssertNothingAnimated(broom.AnimatedParts);
            Assert.Equal(0d, broom.HeadTilt.Angle);
        });
    }

    [Fact]
    public void A_new_run_takes_over_from_a_settle_still_going()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = RunningBroom();
            SeekTo(broom, 1100);
            broom.IsAnimating = false;
            Assert.True(broom.IsSettling);

            broom.IsAnimating = true;

            Assert.NotNull(broom.Clock);
            Assert.False(broom.IsSettling);
            Assert.Equal(30, Timeline.GetDesiredFrameRate(broom.Clock));

            broom.Halt();
            WpfClock.Tick();
        });
    }

    [Fact]
    public void Holding_the_run_holds_the_clock_and_releasing_it_carries_on()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = RunningBroom();
            var clock = broom.Clock!;
            WpfClock.Tick();
            Thread.Sleep(60);
            WpfClock.Tick();

            broom.IsHeld = true;

            // The clock's own reading is not the proof, it settles by a millisecond or two as the pause
            // takes hold. What matters is that it stops carrying the animation forward.
            Assert.True(WpfClock.TickUntil(() => clock.GetCurrentGlobalSpeed(broom) == 0), "the broom kept running");
            Assert.False(broom.IsSettling);
            var held = Values(broom);

            Thread.Sleep(60);
            WpfClock.Tick();
            Assert.Equal(held, Values(broom));

            broom.IsHeld = false;
            Assert.True(
                WpfClock.TickUntil(() => (clock.GetCurrentGlobalSpeed(broom) ?? 0) > 0),
                "the broom's clock did not start again");

            Thread.Sleep(60);
            WpfClock.Tick();
            Assert.NotEqual(held, Values(broom));

            broom.Halt();
            WpfClock.Tick();
        });
    }

    [Fact]
    public void Hiding_the_window_pauses_the_broom_and_restoring_it_resumes()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = RunningBroom();
            var clock = broom.Clock!;
            WpfClock.Tick();
            Thread.Sleep(60);
            WpfClock.Tick();

            broom.ApplyWindowVisibility(false);
            Assert.True(WpfClock.TickUntil(() => clock.GetCurrentGlobalSpeed(broom) == 0), "the broom kept running while hidden");
            var held = Values(broom);

            Thread.Sleep(60);
            WpfClock.Tick();
            Assert.Equal(held, Values(broom));

            broom.ApplyWindowVisibility(true);
            Assert.True(
                WpfClock.TickUntil(() => (clock.GetCurrentGlobalSpeed(broom) ?? 0) > 0),
                "restoring the window never resumed the broom");

            Thread.Sleep(60);
            WpfClock.Tick();
            Assert.NotEqual(held, Values(broom));

            broom.Halt();
            WpfClock.Tick();
        });
    }

    /// <summary>Restoring a hidden window must never resume a run the user held on purpose, and the hold being lifted must never resume a window still out of sight.</summary>
    [Fact]
    public void A_hold_and_a_hidden_window_never_resume_each_other()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = RunningBroom();
            var clock = broom.Clock!;
            WpfClock.Tick();
            Thread.Sleep(60);
            WpfClock.Tick();

            broom.IsHeld = true;
            Assert.True(WpfClock.TickUntil(() => clock.GetCurrentGlobalSpeed(broom) == 0), "the hold never took");

            broom.ApplyWindowVisibility(false);
            broom.ApplyWindowVisibility(true);
            Thread.Sleep(60);
            WpfClock.Tick();
            Assert.Equal(0, clock.GetCurrentGlobalSpeed(broom));

            // The reverse order: hidden first, then held and released while still hidden.
            broom.ApplyWindowVisibility(false);
            broom.IsHeld = false;
            Thread.Sleep(60);
            WpfClock.Tick();
            Assert.Equal(0, clock.GetCurrentGlobalSpeed(broom));

            broom.ApplyWindowVisibility(true);
            Assert.True(
                WpfClock.TickUntil(() => (clock.GetCurrentGlobalSpeed(broom) ?? 0) > 0),
                "with neither reason left the broom never started again");

            broom.Halt();
            WpfClock.Tick();
        });
    }

    /// <summary>A run starting while the window is out of sight starts held: the clock is paused from the first tick.</summary>
    [Fact]
    public void A_run_started_while_the_window_is_hidden_starts_paused()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = new AnimatedBroomIcon();
            broom.ApplyWindowVisibility(false);
            broom.IsAnimating = true;

            var clock = broom.Clock!;
            Assert.NotNull(clock);
            Assert.True(WpfClock.TickUntil(() => clock.GetCurrentGlobalSpeed(broom) == 0), "the broom ran while the window was hidden");

            broom.ApplyWindowVisibility(true);
            Assert.True(
                WpfClock.TickUntil(() => (clock.GetCurrentGlobalSpeed(broom) ?? 0) > 0),
                "restoring the window never started the broom");

            broom.Halt();
            WpfClock.Tick();
        });
    }

    /// <summary>
    /// Hard limits: only the head ever rotates and never past 8 degrees, the dust never gets more opaque than
    /// 0.6, a stroke takes at least 2.4 s, the endless motion runs at 30 fps, and every animation addresses an
    /// element (a transform as a storyboard target is accepted and then never applied).
    /// </summary>
    [Fact]
    public void The_motion_never_exceeds_its_hard_limits()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = RunningBroom();
            var loop = broom.Clock!;
            Assert.Equal(30, Timeline.GetDesiredFrameRate(loop));

            foreach (var child in loop.Children)
            {
                var target = Storyboard.GetTarget(child);
                Assert.IsAssignableFrom<UIElement>(target);

                var path = Storyboard.GetTargetProperty(child)?.Path ?? string.Empty;
                var rotates = path.Contains("Angle", StringComparison.Ordinal);
                var isOpacity = path.EndsWith("Opacity", StringComparison.Ordinal);
                var isScale = path.Contains("Scale", StringComparison.Ordinal);

                Assert.False(isScale, $"{path}: nothing scales");
                if (rotates)
                    Assert.Same(broom.BroomHead, target);

                double peak = child switch
                {
                    DoubleAnimation da => Math.Max(Math.Abs(da.From ?? 0), Math.Abs(da.To ?? 0)),
                    DoubleAnimationUsingKeyFrames kf => kf.KeyFrames.Cast<DoubleKeyFrame>().Max(k => Math.Abs(k.Value)),
                    _ => 0,
                };

                if (rotates)
                    Assert.True(peak <= AnimatedBroomIcon.MaxTiltDegrees, $"{path} tilts to {peak} degrees");
                if (isOpacity)
                    Assert.True(peak <= AnimatedBroomIcon.DustPeakOpacity, $"{path} peaks at opacity {peak}");

                // The period of whatever repeats: its duration, doubled when it runs back.
                if (child.RepeatBehavior == RepeatBehavior.Forever)
                {
                    var period = child.Duration.TimeSpan.TotalMilliseconds * (child.AutoReverse ? 2 : 1);
                    Assert.True(period >= 2400, $"{path} repeats every {period} ms, below the agreed 2.4 s floor");
                }
            }

            // No rotation sits anywhere but the head's own transform.
            Assert.Equal(
                1,
                loop.Children.Count(c => (Storyboard.GetTargetProperty(c)?.Path ?? string.Empty).Contains("Angle", StringComparison.Ordinal) && c.RepeatBehavior == RepeatBehavior.Forever));

            Assert.True(AnimatedBroomIcon.StrokeMs >= 2400);
            Assert.Equal(8, AnimatedBroomIcon.MaxTiltDegrees);
            Assert.Equal(600, AnimatedBroomIcon.SettleMs);

            broom.Halt();
            WpfClock.Tick();
        });
    }

    /// <summary>With Windows animations off no clock exists at all: the static broom carries the state.</summary>
    [Fact]
    public void With_animations_off_no_clock_is_started()
    {
        WpfHarness.OnUiThread(() =>
        {
            MotionPreference.AnimationsEnabledForTest = false;

            var broom = new AnimatedBroomIcon { IsAnimating = true };
            Assert.Null(broom.Clock);

            broom.IsAnimating = false;
            Assert.Null(broom.Clock);
            WpfClock.AssertNothingAnimated(broom.AnimatedParts);
        });
    }

    /// <summary>Windows animations switched off while a run is going take the motion away, switching them on again brings it back, and an unloaded icon no longer listens.</summary>
    [Fact]
    public void Switching_animations_off_and_on_while_running_follows_the_setting_and_stops_listening_when_unloaded()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broom = new AnimatedBroomIcon();
            broom.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.True(broom.IsWatchingMotionPreference);
            broom.IsAnimating = true;
            Assert.NotNull(broom.Clock);

            var animationsChanged = new System.ComponentModel.PropertyChangedEventArgs(nameof(SystemParameters.ClientAreaAnimation));
            MotionPreference.AnimationsEnabledForTest = false;
            broom.OnSystemParameterChanged(null, animationsChanged);
            Assert.Null(broom.Clock);
            WpfClock.AssertNothingAnimated(broom.AnimatedParts);

            // Another system value changing leaves the icon alone.
            MotionPreference.AnimationsEnabledForTest = true;
            broom.OnSystemParameterChanged(null, new System.ComponentModel.PropertyChangedEventArgs(nameof(SystemParameters.HighContrast)));
            Assert.Null(broom.Clock);

            broom.OnSystemParameterChanged(null, animationsChanged);
            Assert.NotNull(broom.Clock);

            broom.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Assert.False(broom.IsWatchingMotionPreference);
            Assert.Null(broom.Clock);
        });
    }

    /// <summary>The cleanup window drives its broom from the run: going while cleaning, held with the run's own pause, settling when it ends.</summary>
    [Fact]
    public void The_cleanup_window_runs_its_broom_with_the_run()
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(
                logging, Path.Combine(TestTempRun.Create("wu-broom-"), "settings.json"));
            var history = new CleanupHistoryService(
                logging, Path.Combine(TestTempRun.Create("wu-broom-history-"), "history.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings, history: history)
            {
                Phase = CleanupPhase.Cleaning,
            };
            WpfHarness.WaitForCleanupCatalog(viewModel);
            var window = new CleanupWindow(viewModel);
            WpfClock.Flush();
            var broom = window.CleaningBroom;

            Assert.True(broom.IsAnimating);
            Assert.NotNull(broom.Clock);
            broom.ApplyWindowVisibility(true);
            var clock = broom.Clock!;

            viewModel.IsPaused = true;
            Assert.True(broom.IsHeld);
            Assert.True(WpfClock.TickUntil(() => clock.GetCurrentGlobalSpeed(broom) == 0), "the run's hold never reached the broom");

            viewModel.IsPaused = false;
            Assert.False(broom.IsHeld);
            Assert.True(
                WpfClock.TickUntil(() => (clock.GetCurrentGlobalSpeed(broom) ?? 0) > 0),
                "the run's resume never reached the broom");

            viewModel.Phase = CleanupPhase.Finished;
            Assert.False(broom.IsAnimating);
            Assert.True(broom.IsSettling);

            broom.Halt();
            Call(window, "StopFinish");
            WpfClock.Tick();
        });
    }

    private static void Call(CleanupWindow window, string method) =>
        typeof(CleanupWindow)
            .GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(window, null);
}
