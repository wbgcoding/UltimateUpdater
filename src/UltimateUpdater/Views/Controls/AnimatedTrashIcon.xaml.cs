using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace UltimateUpdater.Views.Controls;

/// <summary>
/// The trash can whose lid opens and closes while an uninstall runs. The lid lifts and tilts about its
/// left end, opens in 300 ms, holds 400 ms, closes in 300 ms and rests 1400 ms (one round = 2.4 s,
/// endless); when the run ends it closes from wherever it is in 300 ms. The body never moves. The numbers
/// are DESIGN.md "Bewegte Symbole". The rotation here is the one allowed exception to "nothing rotates":
/// this lid, within <see cref="MaxTiltDegrees"/>.
/// </summary>
public partial class AnimatedTrashIcon
{
    /// <summary>One round: open, hold, close, rest.</summary>
    internal const int PeriodMs = 2400;

    internal const int OpenMs = 300;
    internal const int HoldMs = 400;
    internal const int CloseMs = 300;

    /// <summary>The largest angle the lid ever has (open).</summary>
    internal const double MaxTiltDegrees = 20;

    /// <summary>How far the lid lifts at the 24 unit size (scaled with the icon).</summary>
    internal const double LiftDistance = 2;

    public AnimatedTrashIcon()
    {
        InitializeComponent();

        // The lid turns about its left end, the point the generated geometry names.
        var pivot = (System.Windows.Point)FindResource("TrashLidPivot");
        LidTilt.CenterX = pivot.X;
        LidTilt.CenterY = pivot.Y;
    }

    /// <summary>Every animated part with the property that moves it (all rest on 0), for the tests that check nothing is left animated.</summary>
    internal (DependencyObject Target, DependencyProperty Property, string Name)[] AnimatedParts =>
    [
        (LidTilt, RotateTransform.AngleProperty, "LidTilt.Angle"),
        (LidLift, TranslateTransform.YProperty, "LidLift.Y"),
    ];

    private const string TiltPath = "(UIElement.RenderTransform).(TransformGroup.Children)[0].(RotateTransform.Angle)";
    private const string LiftPath = "(UIElement.RenderTransform).(TransformGroup.Children)[1].(TranslateTransform.Y)";

    protected override Storyboard? BuildMotion(bool settle)
    {
        var storyboard = new Storyboard();

        if (settle)
        {
            // Closes from wherever it is right now, the same ease as the close of a round.
            AddClose(storyboard, LidTilt, RotateTransform.AngleProperty, TiltPath);
            AddClose(storyboard, LidLift, TranslateTransform.YProperty, LiftPath);
            return storyboard;
        }

        // Tilting counter-clockwise about the left end raises the right end; the lid lifts up (negative y) at the same time.
        AddRound(storyboard, TiltPath, -MaxTiltDegrees);
        AddRound(storyboard, LiftPath, -LiftDistance);
        return storyboard;
    }

    /// <summary>One endless round of one property: closed, open (ease out), hold, closed (ease in), rest.</summary>
    private void AddRound(Storyboard storyboard, string path, double open)
    {
        var openAt = TimeSpan.FromMilliseconds(OpenMs);
        var holdEnd = TimeSpan.FromMilliseconds(OpenMs + HoldMs);
        var closedAt = TimeSpan.FromMilliseconds(OpenMs + HoldMs + CloseMs);

        var round = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(PeriodMs),
            RepeatBehavior = RepeatBehavior.Forever,
        };
        round.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        round.KeyFrames.Add(new EasingDoubleKeyFrame(open, KeyTime.FromTimeSpan(openAt))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        round.KeyFrames.Add(new DiscreteDoubleKeyFrame(open, KeyTime.FromTimeSpan(holdEnd)));
        round.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(closedAt))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        });
        round.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(PeriodMs))));
        Storyboard.SetTarget(round, TrashLid);
        Storyboard.SetTargetProperty(round, new PropertyPath(path));
        storyboard.Children.Add(round);
    }

    /// <summary>One part from where it is right now to its rest value 0. The animation addresses the lid element, never the transform itself.</summary>
    private void AddClose(Storyboard storyboard, DependencyObject part, DependencyProperty property, string path)
    {
        var from = (double)part.GetValue(property);
        var close = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(CloseMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(close, TrashLid);
        Storyboard.SetTargetProperty(close, new PropertyPath(path));
        storyboard.Children.Add(close);
    }
}
