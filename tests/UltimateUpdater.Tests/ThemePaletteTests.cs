using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Tests;

/// <summary>
/// The light theme paints an opaque page like the dark one and its palette is written over the dark one,
/// never removed: a Mica backdrop made the client area black where DWM drew none, and a removed key left
/// hand-resolved lookups on the dark brush after a dark to light switch.
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class ThemePaletteTests
{
    /// <summary>The ten surface keys and the light colour each one gets (WPF-UI's light theme dictionary),
    /// written out literally so the expectation never derives from the code under test.</summary>
    private static readonly (string Key, Color Color)[] LightPalette =
    [
        ("ApplicationBackgroundBrush", Color.FromRgb(0xFA, 0xFA, 0xFA)),
        ("CardBackgroundFillColorDefaultBrush", Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)),
        ("ControlFillColorDefaultBrush", Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)),
        ("ControlStrokeColorDefaultBrush", Color.FromArgb(0x0F, 0x00, 0x00, 0x00)),
        ("CardStrokeColorDefaultBrush", Color.FromArgb(0x0F, 0x00, 0x00, 0x00)),
        ("TextFillColorPrimaryBrush", Color.FromArgb(0xE4, 0x00, 0x00, 0x00)),
        ("TextFillColorSecondaryBrush", Color.FromArgb(0x9E, 0x00, 0x00, 0x00)),
        ("TextFillColorTertiaryBrush", Color.FromArgb(0x72, 0x00, 0x00, 0x00)),
        ("SolidBackgroundFillColorBaseBrush", Color.FromRgb(0xF3, 0xF3, 0xF3)),
        ("LayerFillColorDefaultBrush", Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
    ];

    private static ThemeService ServiceWithWindow(out Window window)
    {
        var service = new ThemeService();
        window = new Window();
        service.AttachWindow(window);
        return service;
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Light_theme_uses_no_backdrop(string theme)
    {
        WpfHarness.OnUiThread(() =>
        {
            try
            {
                var service = ServiceWithWindow(out var window);

                service.Apply(theme);

                Assert.Equal(WindowBackdropType.None, service.CurrentBackdrop);
                Assert.Equal(WindowBackdropType.None, ThemeService.ActiveBackdrop);
                window.Close();
            }
            finally
            {
                WpfHarness.ApplyTheme(ApplicationTheme.Light);
            }
        });
    }

    [Fact]
    public void Switching_dark_to_light_overwrites_every_palette_key()
    {
        WpfHarness.OnUiThread(() =>
        {
            var resources = Application.Current!.Resources;
            try
            {
                var service = ServiceWithWindow(out var window);

                service.Apply("dark");
                Assert.Equal(Color.FromRgb(0x20, 0x20, 0x20), ((SolidColorBrush)resources["ApplicationBackgroundBrush"]).Color);

                service.Apply("light");

                foreach (var (key, color) in LightPalette)
                {
                    // Read from Application.Resources itself, not through a merged dictionary: the key must be
                    // present and own the light colour, never be removed.
                    Assert.True(resources.Contains(key), key);
                    var brush = Assert.IsType<SolidColorBrush>(resources[key]);
                    Assert.Equal(color, brush.Color);
                    Assert.Equal(1.0, brush.Opacity);
                }

                window.Close();
            }
            finally
            {
                WpfHarness.ApplyTheme(ApplicationTheme.Light);
            }
        });
    }

    [Fact]
    public void High_contrast_after_light_still_writes_system_colours()
    {
        WpfHarness.OnUiThread(() =>
        {
            var resources = Application.Current!.Resources;
            try
            {
                // The state a light session leaves behind when high contrast is switched on.
                ThemeService.ApplySurfaceOverrides(highContrast: false, dark: false);
                Assert.Equal(Color.FromRgb(0xFA, 0xFA, 0xFA), ((SolidColorBrush)resources["ApplicationBackgroundBrush"]).Color);

                ThemeService.ApplySurfaceOverrides(highContrast: true, dark: false);

                Assert.Same(SystemColors.WindowBrush, resources["ApplicationBackgroundBrush"]);
                Assert.Same(SystemColors.WindowBrush, resources["CardBackgroundFillColorDefaultBrush"]);
                Assert.Same(SystemColors.WindowTextBrush, resources["TextFillColorPrimaryBrush"]);
                Assert.Same(SystemColors.WindowFrameBrush, resources["ControlStrokeColorDefaultBrush"]);
            }
            finally
            {
                WpfHarness.ApplyTheme(ApplicationTheme.Light);
            }
        });
    }
}
