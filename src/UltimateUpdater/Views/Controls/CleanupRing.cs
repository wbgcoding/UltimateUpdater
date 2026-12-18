using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using UltimateUpdater.Views.Behaviors;
using UltimateUpdater.Views.Converters;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace UltimateUpdater.Views.Controls;

/// <summary>
/// The progress ring of the cleanup dialog, drawn by hand: a quiet track, an accent arc with round caps that
/// follows a target value, and a short shimmer arc that circles while the run has no percentage yet.
///
/// The arc never restarts an animation. It is a follower: every frame it moves a share of the remaining
/// distance towards <see cref="Target"/> (exponential smoothing, speed-limited), so a new target mid-way just
/// bends the motion and a run of small steps reads as one continuous sweep. A change of meaning (choosing to
/// running, finished to choosing) goes through <see cref="Restart"/>: the old arc fades out, the ring empties
/// unseen and the new one grows from twelve o'clock, instead of the arc gliding backwards.
///
/// Reduced motion (Windows "Show animations" off), a minimised window (<see cref="IsSuspended"/>) and
/// <see cref="Snap"/> put the value on its target at once and draw no shimmer. <see cref="Completion"/> blends
/// the arc from the accent to the success colour. The clock is <c>CompositionTarget.Rendering</c>, hooked only
/// while something moves; <see cref="Advance"/> is the same step for a test.
/// </summary>
public sealed class CleanupRing : FrameworkElement
{
    /// <summary>The radius of the arc's centre line, and the stroke around it. The box is 2 * radius + stroke.</summary>
    public const double Radius = 105;

    public const double StrokeWidth = 16;

    public const double BoxSize = 2 * Radius + StrokeWidth;

    /// <summary>Time constant of the follower. About 0.2 s reads as smooth without lagging behind the numbers.</summary>
    private const double Tau = 0.22;

    /// <summary>The fastest the arc sweeps, in percent per second (about half a turn per second), so a jump from 0 to 100 stays a sweep.</summary>
    private const double MaxSpeed = 140;

    /// <summary>The slowest the arc moves while it still has some way to go, in percent per second.</summary>
    private const double MinSpeed = 16;

    /// <summary>Within this distance of the target the ring counts as arrived and the clock is let go.</summary>
    private const double ArrivedWithin = 0.3;

    private const double FadeOutSeconds = 0.14;
    private const double FadeInSeconds = 0.22;
    private const double ShimmerFadeSeconds = 0.3;

    /// <summary>The shimmer's sweep length in degrees and its speed in degrees per second.</summary>
    private const double ShimmerSweep = 72;

    private const double ShimmerSpeed = 230;

    public static readonly DependencyProperty CompletionProperty = DependencyProperty.Register(
        nameof(Completion), typeof(double), typeof(CleanupRing),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, null, (_, v) => Math.Clamp((double)v, 0d, 1d)));

    public static readonly DependencyProperty IsIndeterminateProperty = DependencyProperty.Register(
        nameof(IsIndeterminate), typeof(bool), typeof(CleanupRing),
        new FrameworkPropertyMetadata(false, (d, _) => ((CleanupRing)d).Wake()));

    public static readonly DependencyProperty IsHeldProperty = DependencyProperty.Register(
        nameof(IsHeld), typeof(bool), typeof(CleanupRing),
        new FrameworkPropertyMetadata(false, (d, _) => ((CleanupRing)d).Wake()));

    public static readonly DependencyProperty IsSuspendedProperty = DependencyProperty.Register(
        nameof(IsSuspended), typeof(bool), typeof(CleanupRing),
        new FrameworkPropertyMetadata(false, (d, e) => ((CleanupRing)d).OnSuspendedChanged((bool)e.NewValue)));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(CleanupRing),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush), typeof(Brush), typeof(CleanupRing),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CompleteBrushProperty = DependencyProperty.Register(
        nameof(CompleteBrush), typeof(Brush), typeof(CleanupRing),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private enum Fade
    {
        None,
        Out,
        In,
    }

    private double _value;
    private double _target;
    private Fade _fade;
    private double _fadeLevel = 1;
    private double _shimmerAngle;
    private double _shimmerLevel;
    private bool _arrivalPending;
    private bool _hooked;
    private long _lastTick;

    public CleanupRing()
    {
        // Theme resources, so a theme switch or high contrast recolours the ring without a rebuild.
        SetResourceReference(TrackBrushProperty, "ControlStrokeColorSecondaryBrush");
        SetResourceReference(FillBrushProperty, "AccentFillColorDefaultBrush");
        SetResourceReference(CompleteBrushProperty, "SystemFillColorSuccessBrush");
        Width = BoxSize;
        Height = BoxSize;
        IsHitTestVisible = false;
        Focusable = false;
        Unloaded += (_, _) => Unhook();
        Loaded += (_, _) => Wake();
    }

    /// <summary>Raised once each time the arc has reached its target (or was put there). The finish waits for it.</summary>
    public event EventHandler? Arrived;

    /// <summary>Raised whenever the shown value may have changed, once per frame while the arc moves. The centre's percentage follows it.</summary>
    public event EventHandler? ValueChanged;

    /// <summary>The arc as it is drawn right now, 0-100.</summary>
    public double Value => _value;

    /// <summary>The figure to print beside the arc: <see cref="Value"/>, except while the old arc fades out for a restart, when the new run's own 0 is what counts.</summary>
    public double ShownValue => _fade == Fade.Out ? 0 : _value;

    /// <summary>Where the arc is heading, 0-100. Setting it follows smoothly, or snaps under reduced motion.</summary>
    public double Target
    {
        get => _target;
        set
        {
            value = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 100);
            if (value == _target && _fade != Fade.Out)
                return;

            _target = value;
            _arrivalPending = true;

            if (!Animates)
                SettleNow();
            else
                Wake();
        }
    }

    /// <summary>0 = accent, 1 = success colour. Driven by the finish.</summary>
    public double Completion
    {
        get => (double)GetValue(CompletionProperty);
        set => SetValue(CompletionProperty, value);
    }

    /// <summary>True while the run has no percentage to show: the shimmer circles instead of an empty ring.</summary>
    public bool IsIndeterminate
    {
        get => (bool)GetValue(IsIndeterminateProperty);
        set => SetValue(IsIndeterminateProperty, value);
    }

    /// <summary>A held run stops the shimmer where it is, like the broom.</summary>
    public bool IsHeld
    {
        get => (bool)GetValue(IsHeldProperty);
        set => SetValue(IsHeldProperty, value);
    }

    /// <summary>Minimised or hidden: nobody sees the sweep, so the arc just stands on its target.</summary>
    public bool IsSuspended
    {
        get => (bool)GetValue(IsSuspendedProperty);
        set => SetValue(IsSuspendedProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? FillBrush
    {
        get => (Brush?)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public Brush? CompleteBrush
    {
        get => (Brush?)GetValue(CompleteBrushProperty);
        set => SetValue(CompleteBrushProperty, value);
    }

    /// <summary>False lets a test own the clock through <see cref="Advance"/> instead of the render loop.</summary>
    internal bool DrivenByRendering { get; set; } = true;

    /// <summary>True when the arc stands on its target with nothing fading, so a finish can follow at once.</summary>
    public bool HasArrived => _fade == Fade.None && Math.Abs(_value - _target) < ArrivedWithin;

    /// <summary>True while a clock is hooked, that is while anything still moves.</summary>
    internal bool IsMoving => _hooked;

    /// <summary>How much of the arc is visible, 0-1: below 1 while the old arc fades out or the new one fades in.</summary>
    internal double ArcOpacity => _fadeLevel;

    /// <summary>The shimmer's strength, 0-1.</summary>
    internal double ShimmerLevel => _shimmerLevel;

    private bool Animates => MotionPreference.AnimationsEnabled && !IsSuspended;

    private bool ShimmerWanted => IsIndeterminate && !IsHeld && Animates;

    /// <summary>Puts the arc on a value at once, target included. For a window opened onto a run already under way.</summary>
    public void Snap(double percent)
    {
        _target = Math.Clamp(double.IsNaN(percent) ? 0 : percent, 0, 100);
        _arrivalPending = true;
        SettleNow();
    }

    /// <summary>
    /// The ring changes meaning (a run starts, the finished picture makes way for the choice): the old arc fades
    /// out, the ring empties while nothing shows, and the arc grows from twelve o'clock towards the new target.
    /// </summary>
    public void Restart(double target)
    {
        target = Math.Clamp(double.IsNaN(target) ? 0 : target, 0, 100);

        if (!Animates || _value < 0.5)
        {
            Snap(0);
            Target = target;
            return;
        }

        _target = target;
        _arrivalPending = true;
        _fade = Fade.Out;
        Wake();
    }

    /// <summary>Lets go of the clock. The ring keeps what it shows; a later change hooks it again.</summary>
    public void Stop() => Unhook();

    /// <summary>One step of the follower, <paramref name="seconds"/> long. The render loop calls this every frame.</summary>
    public void Advance(double seconds)
    {
        seconds = Math.Clamp(seconds, 0, 0.1);
        var changed = false;

        switch (_fade)
        {
            case Fade.Out:
                _fadeLevel = Math.Max(0, _fadeLevel - seconds / FadeOutSeconds);
                if (_fadeLevel <= 0)
                {
                    _value = 0;
                    _fade = Fade.In;
                }

                changed = true;
                break;
            case Fade.In:
                _fadeLevel = Math.Min(1, _fadeLevel + seconds / FadeInSeconds);
                if (_fadeLevel >= 1)
                    _fade = Fade.None;

                changed = true;
                break;
        }

        if (_fade != Fade.Out && _value != _target)
        {
            var distance = _target - _value;
            var step = distance * (1 - Math.Exp(-seconds / Tau));
            var limit = MaxSpeed * seconds;

            // The pure exponential tail crawls for over a second towards its last percent; a small floor on the
            // speed lets the arc come to rest in a calm, finite time without a visible stop-and-go.
            var floor = Math.Min(MinSpeed * seconds, Math.Abs(distance));
            step = Math.Sign(distance) * Math.Max(Math.Abs(step), floor);
            step = Math.Clamp(step, -limit, limit);

            _value = Math.Abs(distance) < ArrivedWithin / 4 ? _target : _value + step;
            changed = true;
        }

        var shimmerGoal = ShimmerWanted ? 1d : 0d;
        if (_shimmerLevel != shimmerGoal && seconds > 0)
        {
            var delta = seconds / ShimmerFadeSeconds;
            _shimmerLevel = shimmerGoal > _shimmerLevel
                ? Math.Min(shimmerGoal, _shimmerLevel + delta)
                : Math.Max(shimmerGoal, _shimmerLevel - delta);
            changed = true;
        }

        if (_shimmerLevel > 0 && !IsHeld)
        {
            _shimmerAngle = (_shimmerAngle + ShimmerSpeed * seconds) % 360;
            changed = true;
        }

        if (changed)
        {
            InvalidateVisual();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }

        if (_arrivalPending && HasArrived)
        {
            _arrivalPending = false;
            Arrived?.Invoke(this, EventArgs.Empty);
        }

        if (!NeedsClock)
            Unhook();
    }

    private bool NeedsClock => _fade != Fade.None || _value != _target || _shimmerLevel > 0 || ShimmerWanted;

    private void SettleNow()
    {
        _value = _target;
        _fade = Fade.None;
        _fadeLevel = 1;
        _shimmerLevel = 0;
        Unhook();
        InvalidateVisual();
        ValueChanged?.Invoke(this, EventArgs.Empty);

        if (_arrivalPending)
        {
            _arrivalPending = false;
            Arrived?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnSuspendedChanged(bool suspended)
    {
        if (suspended)
            SettleNow();
    }

    /// <summary>Something that moves the ring changed: hook the clock if there is anything to do.</summary>
    private void Wake()
    {
        if (NeedsClock)
            Hook();
    }

    private void Hook()
    {
        if (_hooked || !DrivenByRendering)
            return;

        _hooked = true;
        _lastTick = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private void Unhook()
    {
        if (!_hooked)
            return;

        _hooked = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = (now - _lastTick) / (double)Stopwatch.Frequency;
        _lastTick = now;
        Advance(seconds);
    }

    protected override Size MeasureOverride(Size availableSize) => new(BoxSize, BoxSize);

    protected override void OnRender(DrawingContext dc)
    {
        const double Centre = Radius + StrokeWidth / 2;

        var track = new Pen(TrackBrush, StrokeWidth);
        dc.DrawEllipse(null, track, new Point(Centre, Centre), Radius, Radius);

        var accent = SolidColour(FillBrush);
        var complete = SolidColour(CompleteBrush);
        var colour = Blend(accent, complete, Completion);

        if (_shimmerLevel > 0)
            DrawShimmer(dc, colour, Centre);

        if (_value <= 0 || _fadeLevel <= 0)
            return;

        // A sliver is a dot wider than the arc, so it fades in rather than popping onto the track.
        var opacity = _fadeLevel * Math.Min(1, _value / 1.5);
        var pen = RoundPen(colour);
        dc.PushOpacity(opacity);
        dc.DrawGeometry(null, pen, PercentToArcConverter.Arc(_value, Radius, 0.01));
        dc.Pop();
    }

    private void DrawShimmer(DrawingContext dc, Color colour, double centre)
    {
        var start = _shimmerAngle * Math.PI / 180;
        var end = start + ShimmerSweep * Math.PI / 180;
        var from = new Point(centre + Radius * Math.Sin(start), centre - Radius * Math.Cos(start));
        var to = new Point(centre + Radius * Math.Sin(end), centre - Radius * Math.Cos(end));

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(from, isFilled: false, isClosed: false);
            context.ArcTo(to, new Size(Radius, Radius), 0, false, SweepDirection.Clockwise, true, false);
        }

        geometry.Freeze();
        dc.PushOpacity(0.72 * _shimmerLevel);
        dc.DrawGeometry(null, RoundPen(colour), geometry);
        dc.Pop();
    }

    private static Pen RoundPen(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        var pen = new Pen(brush, StrokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        return pen;
    }

    private static Color SolidColour(Brush? brush) =>
        brush is SolidColorBrush solid ? solid.Color : Colors.Gray;

    /// <summary>The colour between two, in straight RGB; the two are close enough in lightness that nothing muddy shows in between.</summary>
    internal static Color Blend(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromArgb(Mix(from.A, to.A), Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }
}
