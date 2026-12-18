using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace UltimateUpdater.Views.Controls;

/// <summary>
/// A check mark that draws itself: <see cref="Progress"/> 0 shows nothing, 1 the whole tick, and in between the
/// stroke has travelled that share of its length (short leg first, then the long one). Round caps and joins.
/// Hand-drawn rather than a glyph because a glyph cannot be revealed along its stroke. The colour is the theme's
/// success brush unless <see cref="Stroke"/> is set.
/// </summary>
public sealed class DrawnCheck : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(DrawnCheck),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, null, (_, v) => Math.Clamp((double)v, 0d, 1d)));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(DrawnCheck),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(DrawnCheck),
        new FrameworkPropertyMetadata(4d, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The corners of the tick in a 36 x 36 box, scaled to the actual size.</summary>
    private static readonly Point[] Corners = [new(6, 19), new(14.5, 27.5), new(30, 9.5)];

    private const double Reference = 36;

    public DrawnCheck()
    {
        SetResourceReference(StrokeProperty, "SystemFillColorSuccessBrush");
        IsHitTestVisible = false;
        Focusable = false;
    }

    /// <summary>How much of the stroke is drawn, 0-1.</summary>
    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    /// <summary>The tick's points for a progress and a box size: the corners it has passed plus the point it has reached. Empty at 0.</summary>
    internal static IReadOnlyList<Point> PointsAt(double progress, double size)
    {
        progress = Math.Clamp(progress, 0, 1);
        var scale = size / Reference;
        var corners = Corners.Select(p => new Point(p.X * scale, p.Y * scale)).ToArray();
        if (progress <= 0)
            return [];

        var first = (corners[1] - corners[0]).Length;
        var second = (corners[2] - corners[1]).Length;
        var reach = progress * (first + second);

        if (reach <= first)
            return [corners[0], Lerp(corners[0], corners[1], reach / first)];

        return [corners[0], corners[1], Lerp(corners[1], corners[2], (reach - first) / second)];
    }

    private static Point Lerp(Point a, Point b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsNaN(Width) ? Reference : Width, double.IsNaN(Height) ? Reference : Height);

    protected override void OnRender(DrawingContext dc)
    {
        var points = PointsAt(Progress, Math.Min(ActualWidth, ActualHeight));
        if (points.Count < 2 || Stroke is null)
            return;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (var i = 1; i < points.Count; i++)
                context.LineTo(points[i], isStroked: true, isSmoothJoin: false);
        }

        geometry.Freeze();
        var pen = new Pen(Stroke, StrokeThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        dc.DrawGeometry(null, pen, geometry);
    }
}
