namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    /// <summary>npm and pip rows run as the user, chocolatey and winget rows ask for admin; the pip row is critical.</summary>
    private static (MainViewModel ViewModel, List<UpdateRowViewModel> Rows) MixedRows()
    {
        var viewModel = Create();
        var rows = AddRows(viewModel,
            Item("a", "Alpha", "npm"),
            Item("b", "Bravo", "chocolatey"),
            Item("c", "Charlie", "pip", critical: true),
            Item("d", "Delta", "winget"),
            Item("e", "Echo", "npm"));
        return (viewModel, rows);
    }

    [Fact]
    public void Select_no_admin_ticks_only_user_scope_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = MixedRows();
            rows[1].IsSelected = true;

            viewModel.SelectNoAdminCommand.Execute(null);

            Assert.Equal([true, false, true, false, true], rows.Select(r => r.IsSelected));
            Assert.True(viewModel.HasSelection);
        });
    }

    [Fact]
    public void Select_critical_only_replaces_the_selection()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = MixedRows();
            rows[0].IsSelected = true;

            viewModel.SelectCriticalOnlyCommand.Execute(null);

            Assert.Equal([false, false, true, false, false], rows.Select(r => r.IsSelected));
        });
    }

    [Fact]
    public void Select_from_source_ticks_only_that_source()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = MixedRows();
            rows[3].IsSelected = true;

            viewModel.SelectFromSourceCommand.Execute("npm");

            Assert.Equal([true, false, false, false, true], rows.Select(r => r.IsSelected));
            Assert.Equal(["chocolatey", "npm", "pip", "winget"], viewModel.SourcesOnScreen().Select(s => s.Id).Order().ToList());
        });
    }

    [Fact]
    public void Select_none_clears()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = MixedRows();
            foreach (var row in rows)
                row.IsSelected = true;

            viewModel.SelectNoneCommand.Execute(null);

            Assert.All(rows, row => Assert.False(row.IsSelected));
            Assert.False(viewModel.HasSelection);
        });
    }

    [Fact]
    public void Rules_leave_rows_that_cannot_be_ticked_alone()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = MixedRows();
            ((IRowActions)viewModel).IgnoreAllVersions(rows[0]);

            viewModel.SelectFromSourceCommand.Execute("npm");

            // The ignored npm row left the table, the other one is ticked.
            Assert.False(rows[0].IsSelected);
            Assert.True(rows[4].IsSelected);
        });
    }
}
