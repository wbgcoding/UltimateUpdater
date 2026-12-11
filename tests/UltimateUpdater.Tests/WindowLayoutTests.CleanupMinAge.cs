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
                item.IsScanning = false;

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
}
