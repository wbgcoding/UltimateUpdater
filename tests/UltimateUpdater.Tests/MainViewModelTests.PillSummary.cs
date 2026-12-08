namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static IEnumerable<string> OwnPills(MainViewModel viewModel) =>
        viewModel.PillView.Cast<ProviderStatusViewModel>().Select(p => p.SourceId);

    [Fact]
    public void Healthy_pills_fold()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create([new OneShotSource("winget"), new OneShotSource("npm"), new OneShotSource("pip"), new OneShotSource("scoop")]);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));

            var loc = LocalizationService.Instance;
            Assert.Empty(OwnPills(viewModel));
            Assert.True(viewModel.PillsSummary.IsVisible);
            Assert.Equal(string.Format(loc["PillsSummary"], 4), viewModel.PillsSummary.Text);
            Assert.Equal(loc["PillsExpandTooltip"], viewModel.PillsSummary.Tooltip);

            // A click on the summary shows every pill plus the way back; a second click folds them again.
            viewModel.TogglePillsCommand.Execute(null);
            Assert.Equal(["npm", "pip", "scoop", "winget"], OwnPills(viewModel).Order().ToList());
            Assert.Equal(loc["PillsCollapse"], viewModel.PillsSummary.Text);
            Assert.True(viewModel.PillsSummary.IsVisible);

            viewModel.TogglePillsCommand.Execute(null);
            Assert.Empty(OwnPills(viewModel));
            Assert.Equal(string.Format(loc["PillsSummary"], 4), viewModel.PillsSummary.Text);

            // The row's items are the summary pill first, then the single pills.
            Assert.Same(viewModel.PillsSummary, viewModel.PillItems[0]);
            Assert.False(viewModel.ShowAllPills);
        });
    }

    [Fact]
    public void Error_pill_stays_single()
    {
        WpfHarness.OnUiThread(() =>
        {
            var broken = new OneShotSource("npm");
            broken.ReportErrorNextScan();
            var viewModel = Create([new OneShotSource("winget"), broken, new OneShotSource("pip")]);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));

            Assert.Equal(["npm"], OwnPills(viewModel));
            Assert.Equal(string.Format(LocalizationService.Instance["PillsSummaryProblems"], 3, 1), viewModel.PillsSummary.Text);
            Assert.True(viewModel.PillsSummary.IsVisible);
        });
    }

    [Fact]
    public void Active_filter_pill_stays_single()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create([new OneShotSource("winget"), new OneShotSource("npm"), new OneShotSource("pip")]);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            Assert.Empty(OwnPills(viewModel));

            viewModel.FilterBySourceCommand.Execute("npm");
            Assert.Equal(["npm"], OwnPills(viewModel));

            // Clearing the filter folds it back.
            viewModel.FilterBySourceCommand.Execute("npm");
            Assert.Empty(OwnPills(viewModel));
        });
    }

    [Fact]
    public void The_summary_is_hidden_when_nothing_is_folded()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create([new OneShotSource("winget")]);
            Assert.False(viewModel.PillsSummary.IsVisible);

            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            Assert.True(viewModel.PillsSummary.IsVisible);

            // Switched off, the only source is noteworthy and stands on its own: nothing left to fold.
            viewModel.ToggleSourceCommand.Execute("winget");
            Assert.False(viewModel.PillsSummary.IsVisible);
            Assert.Equal(["winget"], OwnPills(viewModel));
        });
    }
}
