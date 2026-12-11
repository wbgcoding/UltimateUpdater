using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfPath = System.Windows.Shapes.Path;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    private static ResourceDictionary LoadMotionIconGeometries() => new()
    {
        Source = new Uri("pack://application:,,,/UltimateUpdater;component/Views/Controls/MotionIconGeometries.xaml"),
    };

    /// <summary>
    /// Every generated part of the broom and the trash can is a real shape inside the 24 box, the lid lies
    /// above the body, the handle end lies up and right of the head, the two halves add up to the glyph,
    /// and the parts paint in both themes.
    /// </summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Motion_icon_parts_render_in_both_themes(string themeName)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme(themeName);
            var geometries = LoadMotionIconGeometries();

            Rect Bounds(string key) => ((Geometry)geometries[key]).Bounds;

            foreach (var key in new[]
                     {
                         "BroomGlyphGeometry", "BroomHandleGeometry", "BroomHeadGeometry",
                         "BroomDust1Geometry", "BroomDust2Geometry", "BroomDust3Geometry",
                         "TrashGlyphGeometry", "TrashLidGeometry", "TrashBodyGeometry",
                     })
            {
                var bounds = Bounds(key);
                Assert.False(bounds.IsEmpty, $"{key} is empty");
                Assert.True(bounds.Width > 0.5 && bounds.Height > 0.5, $"{key} is smaller than half a unit: {bounds}");
                Assert.True(bounds.Left >= -0.01 && bounds.Top >= -0.01 && bounds.Right <= 24.01 && bounds.Bottom <= 24.01,
                    $"{key} leaves the 24 box: {bounds}");
            }

            // Trash: the lid sits above the body, the seam is shared (no gap, no overlap beyond rounding).
            var lid = Bounds("TrashLidGeometry");
            var body = Bounds("TrashBodyGeometry");
            Assert.True(lid.Top < body.Top, $"lid {lid} must start above body {body}");
            Assert.True(lid.Bottom <= body.Top + 0.05, $"lid {lid} must end where the body {body} starts");
            Assert.True(lid.Width > body.Width * 0.9, "the lid bar spans the full width of the can");

            // Broom: the handle end is up and right of the head, and together they make the glyph.
            var handle = Bounds("BroomHandleGeometry");
            var head = Bounds("BroomHeadGeometry");
            var glyph = Bounds("BroomGlyphGeometry");
            Assert.True(handle.Right > head.Right && handle.Top < head.Top, $"handle {handle} must lie up and right of the head {head}");
            var union = Rect.Union(handle, head);
            Assert.True(Math.Abs(union.Width - glyph.Width) < 0.05 && Math.Abs(union.Height - glyph.Height) < 0.05,
                $"handle + head {union} must equal the glyph {glyph}");

            // The dust sits outside the head (below and left of the bristle edge), never over the handle.
            for (var index = 1; index <= 3; index++)
            {
                var dust = Bounds($"BroomDust{index}Geometry");
                Assert.True(dust.Right < head.Right && dust.Top > handle.Bottom, $"dust {index} {dust} is not beside the bristles");
            }

            // The two pivots lie on their parts.
            var broomPivot = (Point)geometries["BroomPivot"];
            Assert.True(Math.Abs(broomPivot.X - handle.Right) < 3 && Math.Abs(broomPivot.Y - handle.Top) < 3, $"broom pivot {broomPivot} should sit at the handle end {handle}");
            var lidPivot = (Point)geometries["TrashLidPivot"];
            Assert.True(Math.Abs(lidPivot.X - lid.Left) < 1.2 && lidPivot.Y > lid.Top && lidPivot.Y < lid.Bottom, $"lid pivot {lidPivot} should sit at the left end of the lid {lid}");

            var window = new Window
            {
                Width = 560,
                Height = 200,
                Content = BuildPartsRow(geometries),
            };
            window.Resources.MergedDictionaries.Add(geometries);
            result = WpfHarness.RenderWindow(window, $"motion-icon-parts-{themeName}", 560, 200);
        });

        AssertRendered(result);
    }

    private static FrameworkElement BuildPartsRow(ResourceDictionary geometries)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12) };
        row.SetResourceReference(Panel.BackgroundProperty, "ApplicationBackgroundBrush");

        WpfPath Part(string key, string brush, double opacity = 1) => new WpfPath
        {
            Data = (Geometry)geometries[key],
            Opacity = opacity,
            // The brush is set through the resource system so the theme decides the colour.
        }.WithFill(brush);

        FrameworkElement Cell(params WpfPath[] parts)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            foreach (var part in parts)
                canvas.Children.Add(part);
            return new Viewbox { Width = 120, Height = 120, Margin = new Thickness(6), Child = canvas };
        }

        row.Children.Add(Cell(Part("BroomHandleGeometry", "TextFillColorPrimaryBrush"), Part("BroomHeadGeometry", "TextFillColorPrimaryBrush")));
        row.Children.Add(Cell(
            Part("BroomHeadGeometry", "TextFillColorPrimaryBrush"),
            Part("BroomDust1Geometry", "TextFillColorSecondaryBrush", 0.6),
            Part("BroomDust2Geometry", "TextFillColorSecondaryBrush", 0.6),
            Part("BroomDust3Geometry", "TextFillColorSecondaryBrush", 0.6)));
        row.Children.Add(Cell(Part("TrashLidGeometry", "TextFillColorPrimaryBrush"), Part("TrashBodyGeometry", "TextFillColorPrimaryBrush")));
        row.Children.Add(Cell(Part("TrashBodyGeometry", "TextFillColorPrimaryBrush")));
        return row;
    }
}

internal static class MotionIconTestExtensions
{
    public static WpfPath WithFill(this WpfPath path, string brushKey)
    {
        path.SetResourceReference(Shape.FillProperty, brushKey);
        return path;
    }
}
