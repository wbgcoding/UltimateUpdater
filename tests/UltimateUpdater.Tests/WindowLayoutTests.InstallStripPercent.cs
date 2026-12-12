using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using UltimateUpdater.Models;
using UltimateUpdater.ViewModels;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The current item's source and exact percent sit under its name in the install strip. At the window's minimum
    /// width the name is what gives way: the percent ("83 %") and the source ("winget") keep the full width their text
    /// asks for, so the percent is never cut off mid-digit.
    /// </summary>
    [Theory]
    [InlineData("de", 83)]
    [InlineData("en", 83)]
    [InlineData("de", 100)]
    public void Install_strip_percent_keeps_its_room_at_the_minimum_width(string language, int percent)
    {
        var cut = new List<string>();
        var checkedTexts = 0;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            var rows = viewModel.Updates.Where(r => r.Item.CanInstall).ToList();
            Assert.True(rows.Count >= 3, "the sample data needs a few installable rows");
            foreach (var batchRow in rows)
            {
                batchRow.BeginInstall();
                viewModel.InstallBatch.Add(batchRow);
            }

            // The widest right-hand block: "x von y fertig", the total size, the downloaded figure and the speed all
            // present squeeze the name column to its minimum.
            foreach (var done in rows.Skip(1))
            {
                done.InstallState = RowInstallState.Succeeded;
                done.EnrichedDownloadSize = 1_100_000_000L / rows.Count;
                done.BytesReceived = 222_900_000L / rows.Count;
            }

            var row = rows[0];
            row.ApplyInstallStatus(new InstallItemStatus(row.Item.SourceId, row.Item.Id, percent, null, null, null)
            {
                BytesReceived = 987_654_000_000,
                BytesTotal = 999_000_000_000,
            });
            row.InstallState = RowInstallState.Running;
            row.BytesPerSecond = 999_000_000;
            row.EnrichedDownloadSize = 999_000_000_000;
            viewModel.IsInstalling = true;

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"main-install-percent-{language}-{percent}", (int)window.MinWidth, (int)window.MinHeight);

            var progress = FindByName<TextBlock>(content, "InstallStripProgressText")!;
            Assert.True(progress.ActualHeight > 0, "the percent was never laid out");
            var sub = (Grid)progress.Parent;
            // The name column's own panel: what it is given (column minus its right margin) is all the room the row has before it is clipped.
            var room = ((FrameworkElement)sub.Parent).ActualWidth;
            foreach (var text in sub.Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) < 2 && t.ActualHeight > 0))
            {
                checkedTexts++;
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                // Against the layout slot: a TextBlock keeps its full width and is only clipped by its slot (margin included in both).
                var slot = LayoutInformation.GetLayoutSlot(text).Width;
                if (text.DesiredSize.Width > slot + 0.5)
                    cut.Add($"'{text.Text}' needs {text.DesiredSize.Width:0.#} but has {slot:0.#}");

                // The name column clips what passes its edge: the text must end inside the room it leaves.
                var slotRight = LayoutInformation.GetLayoutSlot(text).Right;
                if (slotRight > room + 0.5)
                    cut.Add($"'{text.Text}' ends at {slotRight:0.#} but the name column leaves {room:0.#}");
            }
        });

        Assert.Equal(2, checkedTexts);
        Assert.True(cut.Count == 0, string.Join("; ", cut));
    }
}

