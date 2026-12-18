using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>A temp row shows its own "only files older than" editor below the description, indented like the
    /// recycle bin's, with the number box wide enough for its digits and the unit beside it (German, longest text).</summary>
    [Fact]
    public void Cleanup_temp_row_shows_the_age_editor_in_german()
    {
        RenderResult? result = null;
        var found = false;
        var unit = string.Empty;
        var label = string.Empty;
        double cardLeftX = 0;
        double rowLeftX = 0;
        double hostWidth = 0;
        double textWidth = double.MaxValue;
        var outsideAdjustable = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            settings.Current.CleanupMinFileAgeHours["user-temp"] = 72;
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            foreach (var item in viewModel.Items)
            {
                item.IsScanning = false;
                item.IsDetailsExpanded = true;
            }

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = window.Content as FrameworkElement;
            result = WpfHarness.RenderWindow(window, "cleanup-min-age-editor-de", (int)window.Width, (int)window.Height);

            if (content is null)
                return;

            ForceExpandAllGroupCards(content);
            content.UpdateLayout();

            // One copy per adjustable row renders; the rest of the cards collapse the same template part.
            var rows = FindAllByName<StackPanel>(content, "MinAgeRow").Where(r => r.ActualWidth > 0 && r.ActualHeight > 0).ToList();
            var tempRow = rows.FirstOrDefault(r => r.DataContext is CleanupItemViewModel { Target.Id: "user-temp" });
            outsideAdjustable = rows.Count(r => r.DataContext is CleanupItemViewModel { HasMinAgeEditor: false });
            var card = FindAllByName<Grid>(content, "ItemRoot")
                .FirstOrDefault(root => root.ActualWidth > 0 && root.DataContext is CleanupItemViewModel { Target.Id: "user-temp" });
            if (tempRow is null || card is null)
                return;

            var numberBox = FindAllByName<Wpf.Ui.Controls.NumberBox>(tempRow, "MinAgeNumberBox").Single();
            var host = numberBox.Template.FindName("PART_ContentHost", numberBox) as FrameworkElement;
            if (host is null)
                return;

            found = true;
            var tempItem = (CleanupItemViewModel)tempRow.DataContext;
            unit = tempItem.MinAgeUnitText;
            label = tempItem.MinAgeLabelText;
            cardLeftX = card.TransformToAncestor(content).Transform(new Point(0, 0)).X;
            rowLeftX = tempRow.TransformToAncestor(content).Transform(new Point(0, 0)).X;
            hostWidth = host.ActualWidth;
            textWidth = new System.Windows.Media.FormattedText("720",
                System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new System.Windows.Media.Typeface(numberBox.FontFamily, numberBox.FontStyle, numberBox.FontWeight, numberBox.FontStretch),
                numberBox.FontSize, System.Windows.Media.Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
        });

        AssertRendered(result);
        Assert.True(found, "the temp row's age editor and its number box must render.");
        Assert.Equal("Tage", unit);
        Assert.Equal("Nur Dateien älter als", label);
        Assert.True(rowLeftX > cardLeftX, "the editor must be indented past the card's left edge.");
        Assert.True(hostWidth >= textWidth, $"the text host is {hostWidth:0.0} px wide, the digits need {textWidth:0.0} px.");
        Assert.Equal(0, outsideAdjustable);
    }

    /// <summary>A tile keeps its age setting inside the "Advanced" section: invisible while the tile is closed
    /// (the default), on screen and in the row once it is opened.</summary>
    [Fact]
    public void Cleanup_tile_hides_the_age_setting_until_advanced_is_opened()
    {
        var shownClosed = -1;
        var advancedClosed = 0;
        var shownOpen = 0;
        string header = string.Empty;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");
            ApplyTheme("light");

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            foreach (var item in viewModel.Items)
                item.IsScanning = false;

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "cleanup-advanced-closed-de", (int)window.Width, (int)window.Height);
            ForceExpandAllGroupCards(content);
            content.UpdateLayout();

            bool IsOnScreen(FrameworkElement e) => e.ActualWidth > 0 && e.ActualHeight > 0;
            shownClosed = FindAllByName<StackPanel>(content, "MinAgeRow").Count(IsOnScreen);
            var adv = FindAllByName<Expander>(content, "AdvancedExpander").Where(IsOnScreen).ToList();
            advancedClosed = adv.Count;
            header = ((CleanupItemViewModel)adv[0].DataContext).AdvancedHeaderText;

            foreach (var item in viewModel.Items)
                item.IsDetailsExpanded = true;
            content.UpdateLayout();
            shownOpen = FindAllByName<StackPanel>(content, "MinAgeRow").Count(IsOnScreen);
        });

        Assert.Equal(0, shownClosed);
        Assert.True(advancedClosed > 0, "the tiles with a setting must show their Advanced toggle.");
        Assert.Equal("Erweitert", header);
        Assert.True(shownOpen > 0, "opening Advanced must show the age setting.");
    }

    /// <summary>The "only files older than" label and the recycle bin's age checkbox read at 4.5:1 or more against the
    /// page in both themes (the checkbox once had no foreground and drew black on the dark page).</summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Cleanup_min_age_texts_are_readable_in_both_themes(string theme)
    {
        var labelContrast = 0.0;
        var checkContrast = 0.0;
        var foundLabel = false;
        var foundCheck = false;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            ApplyTheme(theme);

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            foreach (var item in viewModel.Items)
            {
                item.IsScanning = false;
                item.IsDetailsExpanded = true;
            }

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"cleanup-min-age-contrast-{theme}", (int)window.Width, (int)window.Height);
            ForceExpandAllGroupCards(content);
            content.UpdateLayout();

            var page = ((System.Windows.Media.SolidColorBrush)window.Background).Color;
            double Contrast(System.Windows.Media.Brush brush)
            {
                var c = ((System.Windows.Media.SolidColorBrush)brush).Color;
                var a = c.A / 255.0;
                var flat = System.Windows.Media.Color.FromRgb(
                    (byte)((c.R * a) + (page.R * (1 - a))),
                    (byte)((c.G * a) + (page.G * (1 - a))),
                    (byte)((c.B * a) + (page.B * (1 - a))));
                return UltimateUpdater.Services.Branding.AccentPalette.Contrast(flat, page);
            }

            var label = FindAllByName<TextBlock>(content, "MinAgeLabel").FirstOrDefault(t => t.ActualWidth > 0);
            if (label is not null)
            {
                foundLabel = true;
                labelContrast = Contrast(label.Foreground);
            }

            var check = FindAllByName<CheckBox>(content, "RecycleAgeCheckBox").FirstOrDefault(t => t.ActualWidth > 0);
            if (check is not null)
            {
                foundCheck = true;
                checkContrast = Contrast(check.Foreground);
            }
        });

        Assert.True(foundLabel, "a min-age label must render.");
        Assert.True(foundCheck, "the recycle bin's age checkbox must render.");
        Assert.True(labelContrast >= 4.5, $"the min-age label has only {labelContrast:0.0}:1 in {theme}.");
        Assert.True(checkContrast >= 4.5, $"the recycle age checkbox has only {checkContrast:0.0}:1 in {theme}.");
    }
}
