namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Reset_filters_shows_hidden_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create([
                new OneShotSource("winget", Item("git", "Git", "winget"), Item("vlc", "VLC", "winget")),
                new OneShotSource("npm", Item("eslint", "eslint", "npm")),
            ]);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            Assert.False(viewModel.ShowResetFilters);

            viewModel.SearchQuery = "no such package";
            viewModel.ShowOnlyCritical = true;
            viewModel.FilterBySourceCommand.Execute("npm");
            viewModel.HideManual = true;

            Assert.False(viewModel.HasResults);
            Assert.True(viewModel.IsFilterHidingEverything);
            Assert.True(viewModel.ShowResetFilters);

            viewModel.ResetFiltersCommand.Execute(null);

            Assert.True(viewModel.HasResults);
            Assert.Equal(3, viewModel.UpdatesView.Cast<UpdateRowViewModel>().Count());
            Assert.Equal(string.Empty, viewModel.SearchQuery);
            Assert.Null(viewModel.SourceFilter);
            Assert.False(viewModel.ShowOnlyCritical);
            Assert.False(viewModel.ShowOnlyPersistentFailures);
            Assert.False(viewModel.HideManual);
            Assert.False(viewModel.ShowResetFilters);
        });
    }

    [Fact]
    public void Reset_filters_is_offered_only_when_a_resettable_filter_hides_everything()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create([new OneShotSource("winget", Item("git", "Git", "winget"))]);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));

            // Every row ignored: the table is empty, but no filter the button could lift is on.
            ((IRowActions)viewModel).IgnoreAllVersions(viewModel.Updates.Single());
            Assert.True(viewModel.IsFilterHidingEverything);
            Assert.False(viewModel.ShowResetFilters);

            // A search that matches nothing is something the button lifts; "show ignored" stays as it was.
            viewModel.ShowIgnored = true;
            viewModel.SearchQuery = "zzz";
            Assert.True(viewModel.ShowResetFilters);
            viewModel.ResetFiltersCommand.Execute(null);
            Assert.True(viewModel.ShowIgnored);
            Assert.True(viewModel.HasResults);
        });
    }
}
