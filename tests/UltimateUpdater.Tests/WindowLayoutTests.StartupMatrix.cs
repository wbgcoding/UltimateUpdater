using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UltimateUpdater.Services.Branding;
using UltimateUpdater.ViewModels.Startup;
using UltimateUpdater.Views.Startup;
using Wpf.Ui.Appearance;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>Every tab in both languages and themes at the default and at the minimum window size.</summary>
    public static IEnumerable<object[]> StartupMatrix()
    {
        foreach (var tab in Enum.GetValues<StartupTab>())
        foreach (var language in new[] { "en", "de" })
        foreach (var theme in new[] { "light", "dark" })
        foreach (var minimum in new[] { false, true })
            yield return [tab, language, theme, minimum];
    }

    /// <summary>
    /// The Startup window with forty apps (and the services and tasks fixtures): the column header is not cut, the dots of
    /// the risk rows show in their colour with enough contrast, and a greyed system row stays readable.
    /// </summary>
    [Theory]
    [MemberData(nameof(StartupMatrix))]
    public void Startup_window_matrix_keeps_header_dots_and_greyed_rows_readable(StartupTab tab, string language, string theme, bool minimum)
    {
        RenderResult? result = null;
        using var fixture = new StartupRenderFixture();

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var window = new StartupWindow(fixture.Create(tab, showSystem: true, many: true));
            var content = (FrameworkElement)window.Content;
            var width = minimum ? (int)window.MinWidth : (int)window.Width;
            var height = minimum ? (int)window.MinHeight : (int)window.Height;
            result = WpfHarness.RenderWindow(window, $"startup-matrix-{tab}-{theme}-{language}-{(minimum ? "min" : "default")}", width, height);

            AssertStartupLaidOut(content);
            AssertStartupHeaderNotCut(content);

            var page = PageColour(theme == "dark" ? ApplicationTheme.Dark : ApplicationTheme.Light);
            if (tab == StartupTab.Apps)
            {
                AssertStartupDotsVisible(content, page);
                AssertStartupGreyedRowsReadable(window, content, page);
            }
        });

        AssertRendered(result);
    }

    /// <summary>A header label that needs more room than its column is cut with an ellipsis, so none may be.</summary>
    private static void AssertStartupHeaderNotCut(FrameworkElement content)
    {
        var header = FindByName<Grid>(content, "TableHeader")!;
        foreach (var label in FindAllDescendants<TextBlock>(header).Where(block => block.ActualWidth > 0 && block.IsVisible))
        {
            var shown = label.ActualWidth;
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(label.DesiredSize.Width <= shown + 0.5, $"the header '{label.Text}' needs {label.DesiredSize.Width:0} px but gets {shown:0}");
        }
    }

    /// <summary>Every risk row in view carries a dot of the right colour, and the dot reaches 3:1 against the page.</summary>
    private static void AssertStartupDotsVisible(FrameworkElement content, Color page)
    {
        var rows = FindAllDescendants<ListBoxItem>(FindByName<ListBox>(content, "RowList")!)
            .Where(item => item.DataContext is StartupRowViewModel { HasRiskDot: true })
            .ToList();
        Assert.NotEmpty(rows);

        var colours = new HashSet<Color>();
        foreach (var item in rows)
        {
            var row = (StartupRowViewModel)item.DataContext;
            var dot = FindAllByName<Border>(item, "RiskDot").Single();
            Assert.True(dot.ActualWidth >= 8 && dot.ActualHeight >= 8, $"the dot of '{row.Name}' is {dot.ActualWidth:0} x {dot.ActualHeight:0}");
            var fill = Assert.IsType<SolidColorBrush>(dot.Background).Color;
            colours.Add(fill);
            var contrast = AccentPalette.Contrast(fill, page);
            Assert.True(contrast >= 3.0, $"the dot of '{row.Name}' ({fill}) is only {contrast:0.0}:1 on the page");
        }

        // Both a red and a yellow row sit in the first screenful of the list, so both colours must appear.
        Assert.True(colours.Count >= 2, "the risk dots all have one colour");
    }

    /// <summary>A dimmed system row (60 percent opacity over the page) keeps its name and its detail text at 4.5:1.</summary>
    private static void AssertStartupGreyedRowsReadable(StartupWindow window, FrameworkElement content, Color page)
    {
        const double Opacity = 0.7;
        var greyed = FindAllDescendants<ListBoxItem>(FindByName<ListBox>(content, "RowList")!)
            .Where(item => item.DataContext is StartupRowViewModel { IsGreyed: true })
            .ToList();
        Assert.NotEmpty(greyed);

        foreach (var key in new[] { "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush" })
        {
            var text = Assert.IsType<SolidColorBrush>(window.FindResource(key)).Color;
            var blended = Color.FromRgb(
                (byte)Math.Round(text.R * Opacity + page.R * (1 - Opacity)),
                (byte)Math.Round(text.G * Opacity + page.G * (1 - Opacity)),
                (byte)Math.Round(text.B * Opacity + page.B * (1 - Opacity)));
            var contrast = AccentPalette.Contrast(blended, page);
            Assert.True(contrast >= 4.5, $"{key} dimmed to {Opacity:P0} is only {contrast:0.0}:1 on the page");
        }

        foreach (var item in greyed)
        {
            var content1 = FindByName<FrameworkElement>(item, "RowContent");
            Assert.NotNull(content1);
            Assert.Equal(Opacity, content1!.Opacity);
        }
    }
}
