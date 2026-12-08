using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static UpdateRowViewModel WingetRow(string id) => new(new UpdateItem
    {
        Id = id, SourceId = "winget", Category = UpdateCategory.Software, Name = id,
        InstalledVersion = "1.0", AvailableVersion = "2.0",
    });

    private static string PublisherOrder(MainViewModel viewModel) =>
        string.Join(",", viewModel.UpdatesView.Cast<UpdateRowViewModel>().Select(r => r.Name));

    [Fact]
    public void Sort_by_publisher_puts_empty_last()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            // "Plain" has no vendor part in its id, so it has no publisher.
            viewModel.Updates.AddRange([WingetRow("Plain"), WingetRow("Bravo.Tool"), WingetRow("Alpha.Tool")]);

            viewModel.SortByCommand.Execute("publisher");
            Assert.Equal("Alpha.Tool,Bravo.Tool,Plain", PublisherOrder(viewModel));
            Assert.False(viewModel.SortDescending);
            Assert.Equal(" ▲", viewModel.PublisherSortGlyph);

            viewModel.SortByCommand.Execute("publisher");
            Assert.True(viewModel.SortDescending);
            Assert.Equal("Bravo.Tool,Alpha.Tool,Plain", PublisherOrder(viewModel));
            Assert.Equal(" ▼", viewModel.PublisherSortGlyph);
        });
    }

    [Fact]
    public void Sort_by_publisher_orders_rows_by_publisher_name()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.Updates.AddRange([WingetRow("Bravo.App"), WingetRow("Alpha.App"), WingetRow("NoVendor")]);

            viewModel.SortByCommand.Execute("publisher");
            Assert.Equal("Alpha.App,Bravo.App,NoVendor", PublisherOrder(viewModel));

            viewModel.SortByCommand.Execute("publisher");
            Assert.Equal("Bravo.App,Alpha.App,NoVendor", PublisherOrder(viewModel));
        });
    }

    [Fact]
    public void Publisher_sort_ignores_case_and_orders_by_name_within_a_publisher()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.Updates.AddRange(
                [WingetRow("Bravo.Two"), WingetRow("apple.Three"), WingetRow("Alpha.Two"), WingetRow("alpha.One")]);

            viewModel.SortByCommand.Execute("publisher");

            // alpha and Alpha are one publisher for the order; the name settles between them.
            Assert.Equal("alpha.One,Alpha.Two,apple.Three,Bravo.Two", PublisherOrder(viewModel));
        });
    }

    [Fact]
    public void Publisher_sort_persists()
    {
        WpfHarness.OnUiThread(() =>
        {
            var settings = NewSettings(out _);
            var viewModel = BuildOver(settings, []);

            viewModel.SortByCommand.Execute("publisher");
            viewModel.SortByCommand.Execute("publisher");
            viewModel.SaveMainTableLayout();

            var reopened = BuildOver(settings, []);
            Assert.Equal("publisher", reopened.SortColumn);
            Assert.True(reopened.SortDescending);
        });
    }
}
