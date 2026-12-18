using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace UltimateUpdater.Services.Branding;

/// <summary>
/// The brushes a bundled brand mark is drawn with on a card of the current theme: the mark in its brand colour (shaded
/// where the plain colour would be too faint) and the faint tile behind it. Resolved by hand from the theme resources, so
/// a window that shows such a mark re-reads these after a theme switch. Shared by the updates table and the cleanup
/// window's browser tiles, so one mark looks the same in both.
/// </summary>
internal static class BrandMarkPainter
{
    /// <summary>Opacity of the colour wash on a tile: enough to read as tinted, little enough to stay a quiet backdrop.</summary>
    private const byte TileWashAlpha = 0x2A;

    /// <summary>
    /// The mark's brush and its tile's brush. A row without a brand mark gets the theme's text colour on a wash of the
    /// accent (a letter or glyph tile); in high contrast neither colour competes with the user's own scheme.
    /// </summary>
    internal static (Brush Mark, Brush Tile) Paint(BrandMark? brandMark)
    {
        var neutralTile = ThemeBrush("ControlFillColorSecondaryBrush");
        var text = ThemeBrush("TextFillColorPrimaryBrush");

        // High contrast is the user's own colour scheme: no wash and no brand colour may compete with it.
        if (System.Windows.SystemParameters.HighContrast)
            return (text, neutralTile);

        if (brandMark is not { } mark)
            return (text, Wash(ThemeColor("AccentFillColorDefaultBrush")) ?? neutralTile);

        var surface = SurfaceColor();
        var tileColor = surface is { } below
            ? BrandMark.Composite(Color.FromArgb(TileWashAlpha, mark.Color.R, mark.Color.G, mark.Color.B), below)
            : (Color?)null;

        // Without a theme to measure against (no Application) the brand colour is simply used.
        var drawn = tileColor is { } tile ? BrandMark.LegibleOn(mark.Color, tile) : mark.Color;
        if (drawn is not { } drawColor)
            return (text, neutralTile);

        var brush = new SolidColorBrush(drawColor);
        brush.Freeze();
        return (brush, Wash(mark.Color)!);
    }

    private static Brush? Wash(Color? color)
    {
        if (color is not { } value)
            return null;

        var brush = new SolidColorBrush(Color.FromArgb(TileWashAlpha, value.R, value.G, value.B));
        brush.Freeze();
        return brush;
    }

    private static Brush ThemeBrush(string resourceKey) =>
        System.Windows.Application.Current?.TryFindResource(resourceKey) as Brush ?? Brushes.Gray;

    private static Color? ThemeColor(string resourceKey) =>
        (System.Windows.Application.Current?.TryFindResource(resourceKey) as SolidColorBrush)?.Color;

    /// <summary>The colour the tile sits on in the current theme: the card fill laid over the page where the card is translucent.</summary>
    private static Color? SurfaceColor()
    {
        if (ThemeColor("CardBackgroundFillColorDefaultBrush") is not { } card)
            return null;

        // Both themes paint an opaque page; the solid base brush is the page colour a translucent card is composited on.
        var page = ThemeColor("ApplicationBackgroundBrush") is { A: 255 } opaquePage ? opaquePage : ThemeColor("SolidBackgroundFillColorBaseBrush");
        return page is { } below ? BrandMark.Composite(card, below) : null;
    }
}
