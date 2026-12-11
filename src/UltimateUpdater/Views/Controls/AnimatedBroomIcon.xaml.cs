using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace UltimateUpdater.Views.Controls;

/// <summary>
/// The broom that sweeps while a cleanup runs. The head tilts and slides sideways about the top of the
/// handle, one stroke there and back in 2.4 s, three dust dots fade in and out once per stroke, and when
/// the run ends the head settles upright in 600 ms. The numbers are DESIGN.md "Bewegte Symbole". The
/// rotation here is the one allowed exception to "nothing rotates": this head, within
/// <see cref="MaxTiltDegrees"/>.
/// </summary>
public partial class AnimatedBroomIcon
{
    /// <summary>One stroke there and back.</summary>
    internal const int StrokeMs = 2400;

    /// <summary>The largest angle the head ever has, either side of upright.</summary>
    internal const double MaxTiltDegrees = 8;

    /// <summary>How far the head slides each way at the 24 unit size, along the seam to the handle (scaled with the icon).</summary>
    internal const double SweepDistance = 2;

    /// <summary>The dust dots never get more opaque than this.</summary>
    internal const double DustPeakOpacity = 0.6;

    /// <summary>The settle at the end of a run.</summary>
    internal const int SettleMs = 600;

    /// <summary>The seam runs at 45 degrees (the handle leaves the head up and to the right), so the slide is the same along both axes.</summary>
    private static readonly double SlideAxis = SweepDistance / Math.Sqrt(2);

    public AnimatedBroomIcon()
    {
        InitializeComponent();

        // The head turns about the top of the handle, the point the generated geometry names.
        var pivot = (System.Windows.Point)FindResource("BroomPivot");
        HeadTilt.CenterX = pivot.X;
        HeadTilt.CenterY = pivot.Y;
    }

    /// <summary>Every animated part with the property that moves it and the value it rests on, for the settle and for the tests that check nothing is left animated.</summary>
    internal (DependencyObject Target, DependencyProperty Property, string Name)[] AnimatedParts =>
    [
        (HeadTilt, RotateTransform.AngleProperty, "HeadTilt.Angle"),
        (HeadSlide, TranslateTransform.XProperty, "HeadSlide.X"),
        (HeadSlide, TranslateTransform.YProperty, "HeadSlide.Y"),
        (BroomDust1, OpacityProperty, "BroomDust1.Opacity"),
        (BroomDust2, OpacityProperty, "BroomDust2.Opacity"),
        (BroomDust3, OpacityProperty, "BroomDust3.Opacity"),
    ];

    protected override Storyboard? BuildMotion(bool settle)
    {
        var storyboard = new Storyboard();

        if (settle)
        {
            AddSettle(storyboard, BroomHead, HeadTilt, RotateTransform.AngleProperty, "(UIElement.RenderTransform).(TransformGroup.Children)[0].(RotateTransform.Angle)");
            AddSettle(storyboard, BroomHead, HeadSlide, TranslateTransform.XProperty, "(UIElement.RenderTransform).(TransformGroup.Children)[1].(TranslateTransform.X)");
            AddSettle(storyboard, BroomHead, HeadSlide, TranslateTransform.YProperty, "(UIElement.RenderTransform).(TransformGroup.Children)[1].(TranslateTransform.Y)");
            AddSettle(storyboard, BroomDust1, BroomDust1, OpacityProperty, "Opacity");
            AddSettle(storyboard, BroomDust2, BroomDust2, OpacityProperty, "Opacity");
            AddSettle(storyboard, BroomDust3, BroomDust3, OpacityProperty, "Opacity");
            return storyboard;
        }

        // The head eases out of upright to the first end of the stroke (half a stroke's travel in half the time), then swings there and back for ever. The tilt and the slide run in phase: the slide goes the way the tilt carries the bristles, so the two add up to one sweep.
        const string TiltPath = "(UIElement.RenderTransform).(TransformGroup.Children)[0].(RotateTransform.Angle)";
        const string SlideXPath = "(UIElement.RenderTransform).(TransformGroup.Children)[1].(TranslateTransform.X)";
        const string SlideYPath = "(UIElement.RenderTransform).(TransformGroup.Children)[1].(TranslateTransform.Y)";

        AddSwing(storyboard, BroomHead, TiltPath, MaxTiltDegrees);
        AddSwing(storyboard, BroomHead, SlideXPath, -SlideAxis);
        AddSwing(storyboard, BroomHead, SlideYPath, -SlideAxis);

        // The dust: each dot fades in and out once per stroke while the head is mid sweep, one after the other along the bristle tips.
        AddDust(storyboard, BroomDust1, 0);
        AddDust(storyboard, BroomDust2, 1);
        AddDust(storyboard, BroomDust3, 2);

        return storyboard;
    }

    /// <summary>The lead-in (upright to one end, in a quarter of the stroke) followed by the endless swing from that end to the other and back; the swing starts exactly where the lead-in ends.</summary>
    private static void AddSwing(Storyboard storyboard, DependencyObject target, string path, double amplitude)
    {
        var half = TimeSpan.FromMilliseconds(StrokeMs / 4);

        var leadIn = new DoubleAnimation(0, -amplitude, half)
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.HoldEnd,
        };
        Storyboard.SetTarget(leadIn, target);
        Storyboard.SetTargetProperty(leadIn, new PropertyPath(path));
        storyboard.Children.Add(leadIn);

        var swing = new DoubleAnimation(-amplitude, amplitude, TimeSpan.FromMilliseconds(StrokeMs / 2))
        {
            BeginTime = half,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(swing, target);
        Storyboard.SetTargetProperty(swing, new PropertyPath(path));
        storyboard.Children.Add(swing);
    }

    private static void AddDust(Storyboard storyboard, DependencyObject dot, int index)
    {
        // Counted from the end of the lead-in, so the dust belongs to the first sweep and then repeats with the stroke.
        var peak = 500 + (150 * index);
        var dust = new DoubleAnimationUsingKeyFrames
        {
            BeginTime = TimeSpan.FromMilliseconds(StrokeMs / 4),
            Duration = TimeSpan.FromMilliseconds(StrokeMs),
            RepeatBehavior = RepeatBehavior.Forever,
        };
        dust.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        dust.KeyFrames.Add(new EasingDoubleKeyFrame(DustPeakOpacity, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(peak)))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut },
        });
        dust.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(peak + 400)))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseIn },
        });
        dust.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(StrokeMs))));
        Storyboard.SetTarget(dust, dot);
        Storyboard.SetTargetProperty(dust, new PropertyPath(UIElement.OpacityProperty));
        storyboard.Children.Add(dust);
    }

    /// <summary>One part from where it is right now to its rest value (0 for every part), eased out. The animation addresses the element that owns the part, never the transform itself.</summary>
    private static void AddSettle(Storyboard storyboard, UIElement owner, DependencyObject part, DependencyProperty property, string path)
    {
        var from = (double)part.GetValue(property);
        var settle = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(SettleMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(settle, owner);
        Storyboard.SetTargetProperty(settle, new PropertyPath(path));
        storyboard.Children.Add(settle);
    }
}
