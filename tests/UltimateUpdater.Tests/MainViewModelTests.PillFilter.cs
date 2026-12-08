namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static MainViewModel CreateTwoSourceTable(out SettingsService settings)
    {
        var viewModel = CreateWithSettings(
            [
                new OneShotSource("winget", Item("git", "Git", "winget"), Item("vlc", "VLC", "winget")),
                new OneShotSource("npm", Item("eslint", "eslint", "npm")),
            ],
            out settings);
        Pump(viewModel.ScanCommand.ExecuteAsync(null));
        return viewModel;
    }

    private static List<string> VisibleSourceIds(MainViewModel viewModel) =>
        viewModel.UpdatesView.Cast<UpdateRowViewModel>().Select(r => r.Item.SourceId).Distinct().Order().ToList();

    [Fact]
    public void Pill_click_filters_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateTwoSourceTable(out _);
            Assert.Equal(["npm", "winget"], VisibleSourceIds(viewModel));

            viewModel.FilterBySourceCommand.Execute("winget");

            Assert.Equal("winget", viewModel.SourceFilter);
            Assert.Equal(["winget"], VisibleSourceIds(viewModel));
            Assert.Equal(2, viewModel.UpdatesView.Cast<object>().Count());
            Assert.True(viewModel.ProviderStatuses.Single(p => p.SourceId == "winget").IsFilterActive);
            Assert.False(viewModel.ProviderStatuses.Single(p => p.SourceId == "npm").IsFilterActive);
            Assert.Contains("winget", viewModel.SourceFilterChipLabel);
        });
    }

    [Fact]
    public void Second_click_clears_the_filter()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateTwoSourceTable(out _);

            viewModel.FilterBySourceCommand.Execute("winget");
            viewModel.FilterBySourceCommand.Execute("winget");

            Assert.Null(viewModel.SourceFilter);
            Assert.Equal(["npm", "winget"], VisibleSourceIds(viewModel));
            Assert.False(viewModel.ProviderStatuses.Single(p => p.SourceId == "winget").IsFilterActive);

            // The toolbar chip clears it as well.
            viewModel.FilterBySourceCommand.Execute("npm");
            viewModel.SourceFilterChipOn = false;

            Assert.Null(viewModel.SourceFilter);
            Assert.False(viewModel.HasSourceFilter);
        });
    }

    [Fact]
    public void Pill_click_never_disables_the_source()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateTwoSourceTable(out var settings);

            viewModel.FilterBySourceCommand.Execute("winget");
            viewModel.FilterBySourceCommand.Execute("npm");
            viewModel.FilterBySourceCommand.Execute("npm");

            Assert.True(viewModel.ProviderStatuses.All(p => p.IsEnabled));
            Assert.DoesNotContain(false, settings.Current.Sources.Values);
        });
    }

    [Fact]
    public void Disable_from_menu_persists()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateTwoSourceTable(out var settings);
            viewModel.FilterBySourceCommand.Execute("winget");

            // The menu entry runs the toggle command.
            viewModel.ToggleSourceCommand.Execute("winget");

            var pill = viewModel.ProviderStatuses.Single(p => p.SourceId == "winget");
            Assert.False(pill.IsEnabled);
            Assert.False(settings.Current.Sources["winget"]);
            Assert.Null(viewModel.SourceFilter);
            Assert.Equal(["npm"], VisibleSourceIds(viewModel));
            Assert.Equal(LocalizationService.Instance["PillEnable"], pill.ToggleMenuText);

            viewModel.ToggleSourceCommand.Execute("winget");

            Assert.True(settings.Current.Sources["winget"]);
            Assert.Equal(LocalizationService.Instance["PillDisable"], pill.ToggleMenuText);
        });
    }

    [Fact]
    public void A_healthy_pill_tooltip_names_the_source_and_its_findings_and_hints_at_the_click()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateTwoSourceTable(out _);
            var pill = viewModel.ProviderStatuses.Single(p => p.SourceId == "winget");

            var tooltip = pill.TooltipText;

            Assert.NotNull(tooltip);
            Assert.Contains(pill.DisplayName, tooltip);
            Assert.Contains(string.Format(LocalizationService.Instance["PillFound"], 2), tooltip);
            Assert.Contains(LocalizationService.Instance["PillClickHint"], tooltip);
        });
    }
}
