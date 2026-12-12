using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Models;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The "major version" tag sits after the name's badges inside the Name lane: at the window's minimum width, even next to a long name, it stays whole inside that lane, and rows without a main-version jump carry none.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Major_version_tag_fits_at_minimum_width(string language)
    {
        RenderResult? result = null;
        var tagRows = 0;
        var plainRows = 0;
        var overflow = new List<string>();

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            viewModel.Updates.Add(new UpdateRowViewModel(Item("OpenJS.NodeJS",
                "Node.js, Systeminstallation für alle Benutzerkonten mit sehr langem Namen",
                "winget", UpdateCategory.DeveloperTools, "20.15.1", "22.6.0")));
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"main-major-tag-{language}", (int)window.MinWidth, (int)window.MinHeight);

            foreach (var row in FindAllByName<Grid>(content, "TableRow"))
            {
                if (row.DataContext is not UpdateRowViewModel vm)
                    continue;

                var tag = FindByName<FrameworkElement>(row, "RowMajorTag");
                if (!vm.IsMajorJump)
                {
                    plainRows++;
                    Assert.True(tag is null || tag.Visibility != Visibility.Visible, "a row without the tag shows none");
                    continue;
                }

                tagRows++;
                Assert.NotNull(tag);
                var (left, width) = ColumnLanes(row);
                var box = tag!.TransformToAncestor(row).TransformBounds(new Rect(0, 0, tag.ActualWidth, tag.ActualHeight));
                var laneRight = left[2] + width[2];
                if (tag.ActualWidth < 20 || box.Left < left[2] - 1 || box.Right > laneRight + 1)
                    overflow.Add($"{vm.Name}: tag {box.Left:0}..{box.Right:0} px, Name lane {left[2]:0}..{laneRight:0} px");
            }
        });

        AssertRendered(result);
        Assert.True(tagRows > 0, "the fixture carries a main-version jump");
        Assert.True(plainRows > 0, "the fixture carries rows without one");
        Assert.True(overflow.Count == 0, string.Join("; ", overflow));
    }
}
