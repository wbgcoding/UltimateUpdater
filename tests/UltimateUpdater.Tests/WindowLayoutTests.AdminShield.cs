using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The admin shield sits after the name's badges inside the Name lane: at the window's minimum width, even next to a long name, it stays whole inside that lane, and rows that raise no prompt carry none.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Shield_column_fits_at_minimum_width(string language)
    {
        RenderResult? result = null;
        var shieldRows = 0;
        var plainRows = 0;
        var overflow = new List<string>();

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-shield-{language}", (int)window.MinWidth, (int)window.MinHeight);

            foreach (var row in FindAllByName<Grid>(content, "TableRow"))
            {
                if (row.DataContext is not UpdateRowViewModel vm)
                    continue;

                var shield = FindByName<FrameworkElement>(row, "RowAdminShield");
                if (!vm.NeedsAdmin)
                {
                    plainRows++;
                    Assert.True(shield is null || shield.Visibility != Visibility.Visible, "a row without the prompt shows no shield");
                    continue;
                }

                shieldRows++;
                Assert.NotNull(shield);
                var (left, width) = ColumnLanes(row);
                var shieldBox = shield!.TransformToAncestor(row).TransformBounds(new Rect(0, 0, shield.ActualWidth, shield.ActualHeight));
                var laneRight = left[2] + width[2];
                if (shield.ActualWidth < 4 || shieldBox.Right > laneRight + 1)
                    overflow.Add($"{vm.Name}: shield {shieldBox.Left:0}..{shieldBox.Right:0} px, Name lane ends at {laneRight:0} px");
            }
        });

        AssertRendered(result);
        Assert.True(shieldRows > 0, "the fixture carries admin rows");
        Assert.True(plainRows > 0, "the fixture carries rows without a prompt");
        Assert.True(overflow.Count == 0, string.Join("; ", overflow));
    }
}
