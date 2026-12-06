using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static (MainViewModel ViewModel, List<UpdateRowViewModel> Rows) FiveRows()
    {
        var viewModel = Create();
        var rows = AddRows(viewModel,
            Item("a", "Alpha", "npm"),
            Item("b", "Bravo", "npm"),
            Item("c", "Charlie", "npm"),
            Item("d", "Delta", "npm"),
            Item("e", "Echo", "npm"));
        return (viewModel, rows);
    }

    [Fact]
    public void Click_toggles_the_row()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = FiveRows();

            viewModel.ClickRow(rows[1], rows, extendRange: false);
            Assert.True(rows[1].IsSelected);
            Assert.Equal(1, rows.Count(r => r.IsSelected));

            viewModel.ClickRow(rows[1], rows, extendRange: false);
            Assert.False(rows[1].IsSelected);
        });
    }

    [Fact]
    public void Shift_click_ticks_the_range_in_view_order()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = FiveRows();

            viewModel.ClickRow(rows[3], rows, extendRange: false);
            viewModel.ClickRow(rows[1], rows, extendRange: true);

            Assert.Equal([false, true, true, true, false], rows.Select(r => r.IsSelected));

            // A range from an unticked anchor clears: the anchor's new state wins.
            viewModel.ClickRow(rows[3], rows, extendRange: false);
            Assert.False(rows[3].IsSelected);
            viewModel.ClickRow(rows[0], rows, extendRange: true);
            Assert.Equal([false, false, false, false, false], rows.Select(r => r.IsSelected));
        });
    }

    [Fact]
    public void Range_skips_rows_that_cannot_be_ticked()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            var rows = AddRows(viewModel,
                Item("a", "Alpha", "npm"),
                ManualItem("epic", "Epic Games Launcher"),
                Item("c", "Charlie", "npm"));

            viewModel.ClickRow(rows[1], rows, extendRange: false);
            Assert.False(rows[1].IsSelected);

            viewModel.ClickRow(rows[0], rows, extendRange: false);
            viewModel.ClickRow(rows[2], rows, extendRange: true);

            Assert.Equal([true, false, true], rows.Select(r => r.IsSelected));
        });
    }
}
