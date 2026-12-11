using System.Windows;
using System.Windows.Media.Animation;

namespace UltimateUpdater.Tests;

/// <summary>
/// The trash can's motion: the lid opens and closes only while an uninstall runs. Like the broom's tests
/// this checks what a snapshot cannot: that exactly one clock exists and it moves the lid and nothing else,
/// that a stop closes the lid and clears the clock, that Windows animations off start no clock at all, and
/// the hard limits (the lid tilts at most 20 degrees, one round takes 2.4 s, 30 fps endless and 60 fps for
/// the settle). A standalone icon is not in any window, so it counts as visible.
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class MotionIconTests : IDisposable
{
    public MotionIconTests() => MotionPreference.AnimationsEnabledForTest = true;

    public void Dispose() => MotionPreference.AnimationsEnabledForTest = null;

    private static AnimatedTrashIcon RunningTrash()
    {
        var trash = new AnimatedTrashIcon { IsAnimating = true };
        Assert.NotNull(trash.Clock);
        return trash;
    }

    private static void SeekTo(AnimatedTrashIcon trash, double milliseconds) =>
        trash.Clock!.SeekAlignedToLastTick(trash, TimeSpan.FromMilliseconds(milliseconds), TimeSeekOrigin.BeginTime);

    [Fact]
    public void Trash_lid_moves_only_while_running()
    {
        WpfHarness.OnUiThread(() =>
        {
            var trash = new AnimatedTrashIcon();

            // At rest: no clock, the lid closed.
            Assert.Null(trash.Clock);
            Assert.Equal(0d, trash.LidTilt.Angle);
            Assert.Equal(0d, trash.LidLift.Y);

            // Running: one clock, and every animation of it addresses the lid element and nothing else.
            trash.IsAnimating = true;
            var loop = trash.Clock;
            Assert.NotNull(loop);
            Assert.False(trash.IsSettling);
            Assert.NotEmpty(loop!.Children);
            Assert.All(loop.Children, child => Assert.Same(trash.TrashLid, Storyboard.GetTarget(child)));

            // Open, hold, closed again and resting: the lid really moves and the body never does.
            var bodyBefore = (trash.TrashBody.Data, trash.TrashBody.RenderTransform, trash.TrashBody.Opacity);
            SeekTo(trash, 300);
            Assert.Equal(-AnimatedTrashIcon.MaxTiltDegrees, trash.LidTilt.Angle, 3);
            Assert.Equal(-AnimatedTrashIcon.LiftDistance, trash.LidLift.Y, 3);
            SeekTo(trash, 150);
            Assert.InRange(trash.LidTilt.Angle, -AnimatedTrashIcon.MaxTiltDegrees + 0.001, -0.001);
            SeekTo(trash, 600);
            Assert.Equal(-AnimatedTrashIcon.MaxTiltDegrees, trash.LidTilt.Angle, 3);
            SeekTo(trash, 1000);
            Assert.Equal(0d, trash.LidTilt.Angle, 3);
            Assert.Equal(0d, trash.LidLift.Y, 3);
            SeekTo(trash, 2000);
            Assert.Equal(0d, trash.LidTilt.Angle, 3);
            Assert.Equal(bodyBefore, (trash.TrashBody.Data, trash.TrashBody.RenderTransform, trash.TrashBody.Opacity));

            // The lid never passes 20 degrees nor lifts past 2 units, at any moment of two rounds.
            for (var at = 0; at <= 4800; at += 50)
            {
                SeekTo(trash, at);
                Assert.InRange(trash.LidTilt.Angle, -AnimatedTrashIcon.MaxTiltDegrees - 0.001, 0.001);
                Assert.InRange(trash.LidLift.Y, -AnimatedTrashIcon.LiftDistance - 0.001, 0.001);
            }

            // Stopped mid-open: the lid closes in 300 ms and the clock is gone afterwards.
            SeekTo(trash, 450);
            var openAngle = trash.LidTilt.Angle;
            Assert.True(openAngle < -1, "the lid is not open at the check point");
            trash.IsAnimating = false;
            Assert.True(trash.IsSettling);
            var settle = trash.Clock!;
            Assert.All(settle.Children, child =>
            {
                var animation = Assert.IsType<DoubleAnimation>(child);
                Assert.Equal(TimeSpan.FromMilliseconds(AnimatedTrashIcon.CloseMs), animation.Duration.TimeSpan);
                Assert.Equal(0d, animation.To);
                Assert.Same(trash.TrashLid, Storyboard.GetTarget(animation));
            });
            Assert.Equal(60, Timeline.GetDesiredFrameRate(settle));
            settle.SeekAlignedToLastTick(trash, TimeSpan.FromMilliseconds(AnimatedTrashIcon.CloseMs + 50), TimeSeekOrigin.BeginTime);
            Assert.True(WpfClock.TickUntil(() => trash.Clock is null), "the closing never finished");
            Assert.False(trash.IsSettling);
            WpfClock.AssertNothingAnimated(trash.AnimatedParts);
            Assert.Equal(0d, trash.LidTilt.Angle);
        });
    }

    [Fact]
    public void The_lid_follows_the_agreed_round_and_never_leaves_its_limits()
    {
        WpfHarness.OnUiThread(() =>
        {
            var trash = RunningTrash();
            var loop = trash.Clock!;
            Assert.Equal(30, Timeline.GetDesiredFrameRate(loop));

            foreach (var child in loop.Children)
            {
                var path = Storyboard.GetTargetProperty(child)?.Path ?? string.Empty;
                Assert.DoesNotContain("Scale", path, StringComparison.Ordinal);

                var keyed = Assert.IsType<DoubleAnimationUsingKeyFrames>(child);
                var peak = keyed.KeyFrames.Cast<DoubleKeyFrame>().Max(k => Math.Abs(k.Value));
                if (path.Contains("Angle", StringComparison.Ordinal))
                    Assert.True(peak <= AnimatedTrashIcon.MaxTiltDegrees, $"{path} tilts to {peak} degrees");

                Assert.Equal(RepeatBehavior.Forever, child.RepeatBehavior);
                Assert.Equal(2400, child.Duration.TimeSpan.TotalMilliseconds);
            }

            Assert.Equal(1, loop.Children.Count(c => (Storyboard.GetTargetProperty(c)?.Path ?? string.Empty).Contains("Angle", StringComparison.Ordinal)));
            Assert.Equal(20, AnimatedTrashIcon.MaxTiltDegrees);
            Assert.Equal(2, AnimatedTrashIcon.LiftDistance);
            Assert.Equal(2400, AnimatedTrashIcon.PeriodMs);
            Assert.Equal(300, AnimatedTrashIcon.OpenMs);
            Assert.Equal(400, AnimatedTrashIcon.HoldMs);
            Assert.Equal(300, AnimatedTrashIcon.CloseMs);

            trash.Halt();
            WpfClock.Tick();
        });
    }

    [Fact]
    public void Halting_the_trash_leaves_no_animated_value_behind()
    {
        WpfHarness.OnUiThread(() =>
        {
            var trash = RunningTrash();
            SeekTo(trash, 450);
            Assert.NotEqual(0d, trash.LidTilt.Angle);

            trash.Halt();
            WpfClock.Tick();

            Assert.Null(trash.Clock);
            WpfClock.AssertNothingAnimated(trash.AnimatedParts);
        });
    }

    /// <summary>With Windows animations off no clock exists at all: the closed can carries the state.</summary>
    [Fact]
    public void With_animations_off_the_lid_stays_closed_and_no_clock_starts()
    {
        WpfHarness.OnUiThread(() =>
        {
            MotionPreference.AnimationsEnabledForTest = false;

            var trash = new AnimatedTrashIcon { IsAnimating = true };
            Assert.Null(trash.Clock);
            Assert.Equal(0d, trash.LidTilt.Angle);

            trash.IsAnimating = false;
            Assert.Null(trash.Clock);
            WpfClock.AssertNothingAnimated(trash.AnimatedParts);
        });
    }

    [Fact]
    public void A_hidden_window_pauses_the_lid_and_restoring_it_resumes()
    {
        WpfHarness.OnUiThread(() =>
        {
            var trash = new AnimatedTrashIcon();
            trash.ApplyWindowVisibility(false);
            trash.IsAnimating = true;

            var clock = trash.Clock!;
            Assert.NotNull(clock);
            Assert.True(WpfClock.TickUntil(() => clock.GetCurrentGlobalSpeed(trash) == 0), "the lid moved while the window was hidden");

            trash.ApplyWindowVisibility(true);
            Assert.True(WpfClock.TickUntil(() => (clock.GetCurrentGlobalSpeed(trash) ?? 0) > 0), "restoring the window never resumed the lid");

            trash.Halt();
            WpfClock.Tick();
        });
    }
}
