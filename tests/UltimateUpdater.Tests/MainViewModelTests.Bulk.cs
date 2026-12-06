using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static List<UpdateRowViewModel> AddRows(MainViewModel viewModel, params UpdateItem[] items)
    {
        var rows = items.Select(i => new UpdateRowViewModel(i)).ToList();
        foreach (var row in rows)
        {
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(UpdateRowViewModel.IsSelected))
                    viewModel.RefreshSelectionState();
            };
        }

        viewModel.Updates.AddRange(rows);
        return rows;
    }

    [Fact]
    public void Selection_summary_counts_admin_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            var rows = AddRows(viewModel,
                Item("Mozilla.Firefox", "Mozilla Firefox", "winget"),
                Item("KB5041585", "Security update", "windowsupdate"),
                Item("eslint", "eslint", "npm"));

            rows[2].IsSelected = true;
            Assert.DoesNotContain("admin", viewModel.SelectionSummary);

            rows[0].IsSelected = true;
            Assert.Contains(viewModel.Loc["SelectionSummaryAdminOne"], viewModel.SelectionSummary);

            rows[1].IsSelected = true;
            Assert.Contains(string.Format(viewModel.Loc["SelectionSummaryAdmin"], 2), viewModel.SelectionSummary);
        });
    }
}
