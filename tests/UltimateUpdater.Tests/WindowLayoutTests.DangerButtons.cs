using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UltimateUpdater.ViewModels.Popups;
using UltimateUpdater.Views.Popups;
using UltimateUpdater.Views.Uninstall;
using Wpf.Ui.Appearance;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The uninstaller's footer button is the quiet red form (DangerOutlineButton: the secondary fill, red label, red
    /// icon, red 1 px border). The label colour read back from the real window must reach 4.5:1 against the fill it sits
    /// on in both themes, the border 3:1 against the page, and a disabled button must read as every disabled button.
    /// </summary>
    [Theory]
    [InlineData(ApplicationTheme.Dark)]
    [InlineData(ApplicationTheme.Light)]
    public void The_uninstall_footer_button_is_a_red_outline_that_is_readable_in_both_themes(ApplicationTheme theme)
    {
        WpfHarness.OnUiThread(() =>
        {
            WpfHarness.ApplyTheme(theme);
            LocalizationService.Instance.Apply("en");

            // Measured enabled (a row ticked): a disabled control is exempt from the contrast minimum, but its label
            // must still not stay red, which would promise a click that does nothing.
            var uninstaller = new UninstallerWindow(CreateUninstallerViewModel());
            var uninstallContent = (FrameworkElement)uninstaller.Content;
            WpfHarness.RenderWindow(uninstaller, $"danger-outline-uninstaller-disabled-{theme}", (int)uninstaller.Width, (int)uninstaller.Height);
            var uninstallButton = FindByName<Wpf.Ui.Controls.Button>(uninstallContent, "UninstallButton")!;
            var uninstallLabel = FindByName<TextBlock>(uninstallContent, "UninstallButtonLabel")!;
            Assert.False(uninstallButton.IsEnabled);
            var critical = Assert.IsType<SolidColorBrush>(uninstaller.FindResource("SystemFillColorCriticalBrush")).Color;
            Assert.NotEqual(critical, (uninstallLabel.Foreground as SolidColorBrush)?.Color);
            Assert.Equal(
                Assert.IsType<SolidColorBrush>(uninstaller.FindResource("TextFillColorDisabledBrush")).Color,
                (uninstallLabel.Foreground as SolidColorBrush)?.Color);

            // A second window with a row ticked (a window can be rendered only once): the enabled button.
            var enabledViewModel = CreateUninstallerViewModel();
            enabledViewModel.AllRows.First(row => row.Selectable && !row.IsRisky).IsSelected = true;
            var enabledWindow = new UninstallerWindow(enabledViewModel);
            var enabledContent = (FrameworkElement)enabledWindow.Content;
            WpfHarness.RenderWindow(enabledWindow, $"danger-outline-uninstaller-{theme}", (int)enabledWindow.Width, (int)enabledWindow.Height);
            uninstallButton = FindByName<Wpf.Ui.Controls.Button>(enabledContent, "UninstallButton")!;
            uninstallLabel = FindByName<TextBlock>(enabledContent, "UninstallButtonLabel")!;
            Assert.True(uninstallButton.IsEnabled);

            // Quiet: not the solid red of the confirmation.
            var rawFill = Assert.IsType<SolidColorBrush>(uninstallButton.Background).Color;
            Assert.NotEqual(Color.FromRgb(0xC4, 0x2B, 0x1C), Color.FromRgb(rawFill.R, rawFill.G, rawFill.B));

            var contrast = AssertReadable(theme, "uninstall button", uninstallLabel, uninstallButton);
            Assert.Equal(critical, (uninstallLabel.Foreground as SolidColorBrush)?.Color);
            var icon = FindFirst<Wpf.Ui.Controls.SymbolIcon>(uninstallButton)!;
            Assert.Equal(critical, (icon.Foreground as SolidColorBrush)?.Color);

            var border = Assert.IsType<SolidColorBrush>(uninstallButton.BorderBrush).Color;
            Assert.Equal(critical, border);
            Assert.Equal(1, uninstallButton.BorderThickness.Left);
            var borderContrast = AccentPalette.Contrast(border, PageColour(theme));
            Assert.True(borderContrast >= 3.0, $"{theme}: the outline {border} on the page is only {borderContrast:0.0}:1.");
        });
    }

    /// <summary>Every destructive confirmation keeps the solid DangerButton; its white label must reach 4.5:1 on the red in both themes.</summary>
    [Theory]
    [InlineData(ApplicationTheme.Dark)]
    [InlineData(ApplicationTheme.Light)]
    public void The_destructive_confirmation_buttons_are_readable_on_their_fill(ApplicationTheme theme)
    {
        WpfHarness.OnUiThread(() =>
        {
            WpfHarness.ApplyTheme(theme);
            LocalizationService.Instance.Apply("en");

            var dialog = new MessageDialogWindow(new MessageDialogViewModel(
                DialogKind.Warning, "Title", "Headline", "Body", "Delete", "Cancel", destructive: true));
            var dialogContent = (FrameworkElement)dialog.Content;
            WpfHarness.RenderWindow(dialog, $"danger-dialog-{theme}", (int)dialog.Width, 300);
            var primary = FindByName<Wpf.Ui.Controls.Button>(dialogContent, "PrimaryButton")!;
            var primaryLabel = Assert.IsType<TextBlock>(primary.Content);
            Assert.Equal("Delete", primaryLabel.Text);
            AssertReadable(theme, "destructive dialog primary", primaryLabel, primary);
        });
    }

    private static Color PageColour(ApplicationTheme theme) =>
        theme == ApplicationTheme.Dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xFA, 0xFA, 0xFA);

    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
                return match;

            if (FindFirst<T>(child) is { } deeper)
                return deeper;
        }

        return null;
    }

    private static double AssertReadable(ApplicationTheme theme, string what, TextBlock label, Wpf.Ui.Controls.Button button)
    {
        var foreground = (label.Foreground as SolidColorBrush)?.Color;
        var rawFill = (button.Background as SolidColorBrush)?.Color;
        Assert.NotNull(foreground);
        Assert.NotNull(rawFill);

        var page = PageColour(theme);
        var a = rawFill!.Value.A / 255.0;
        byte Mix(byte s, byte b) => (byte)((s * a) + (b * (1 - a)));
        var fill = Color.FromRgb(Mix(rawFill.Value.R, page.R), Mix(rawFill.Value.G, page.G), Mix(rawFill.Value.B, page.B));
        var contrast = AccentPalette.Contrast(foreground!.Value, fill);
        Assert.True(contrast >= 4.5, $"{theme}: {what} label {foreground} on fill {fill} is only {contrast:0.0}:1.");
        return contrast;
    }
}
