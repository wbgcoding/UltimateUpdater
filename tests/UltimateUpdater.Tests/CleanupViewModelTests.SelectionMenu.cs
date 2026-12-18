using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    [Fact]
    public void SelectAllExceptRisky_never_ticks_red_or_drive_optimisation_rows()
    {
        var viewModel = Create(CreateSettings());
        viewModel.SelectAllExceptRiskyCommand.Execute(null);

        var shown = viewModel.Items.Where(i => i.Target.DefaultVisible).ToList();
        Assert.Contains(shown, i => i.Target.RiskLevel == CleanupRiskLevel.Risky);

        Assert.All(shown.Where(i => i.Target.RiskLevel == CleanupRiskLevel.Risky), i => Assert.False(i.IsSelected, i.Target.Id));
        Assert.All(shown.Where(i => i.Target.Kind == CleanupKind.Defragmentation), i => Assert.False(i.IsSelected, i.Target.Id));
        Assert.All(
            shown.Where(i => CleanupHeadlessRules.AllowsBulkSelection(i.Target)),
            i => Assert.True(i.IsSelected, i.Target.Id));
        Assert.All(shown.Where(i => i.Target.Kind == CleanupKind.HibernationInfo), i => Assert.False(i.IsSelected, i.Target.Id));
    }

    private static CleanupViewModel CreateWithEdge()
    {
        CleanupCatalog.BrowsersForTest.Value =
        [
            new InstalledBrowser("edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"],
                [new BrowserProfile("Default", @"C:\fake\Default", @"C:\fake\Default")]),
        ];
        try
        {
            return Create(CreateSettings());
        }
        finally
        {
            CleanupCatalog.BrowsersForTest.Value = null;
        }
    }

    [Fact]
    public void SelectAll_and_the_group_toggle_leave_personal_browser_data_and_old_restore_points_alone()
    {
        var viewModel = CreateWithEdge();
        ElevationService.IsElevatedForTest.Value = true;
        var personal = viewModel.Items.Where(i => i.Target.Kind == CleanupKind.BrowserData && i.Target.Browser!.Kind is not (BrowserDataKind.Cache or BrowserDataKind.WebsiteCache)).ToList();
        Assert.NotEmpty(personal);
        var restorePoints = viewModel.Items.Single(i => i.Target.Kind == CleanupKind.RestorePoints);

        viewModel.ShowAllCategories = true;
        viewModel.SelectAllExceptRiskyCommand.Execute(null);

        Assert.All(personal, row => Assert.False(row.IsSelected, row.Target.Id));
        Assert.False(restorePoints.IsSelected);
        Assert.Contains(viewModel.Items, i => i.Target.Kind == CleanupKind.BrowserData && i.Target.Browser!.Kind == BrowserDataKind.Cache && i.IsSelected);

        foreach (var item in viewModel.Items)
            item.IsSelected = false;
        foreach (var group in viewModel.Groups)
        {
            group.ToggleSelectionCommand.Execute(null);
            Assert.All(group.Items.Where(i => personal.Contains(i) || i == restorePoints), row => Assert.False(row.IsSelected, row.Target.Id));
        }
    }

    [Fact]
    public void A_group_header_toggle_never_ticks_a_risky_row()
    {
        var viewModel = Create(CreateSettings());
        ElevationService.IsElevatedForTest.Value = true;
        var group = viewModel.Groups.First(g => g.Items.Any(i => i.Target.RiskLevel == CleanupRiskLevel.Risky && i.Target.DefaultVisible));
        var risky = group.Items.Where(i => i.Target.RiskLevel == CleanupRiskLevel.Risky).ToList();
        foreach (var item in group.Items)
            item.IsSelected = false;

        group.ToggleSelectionCommand.Execute(null);

        Assert.All(risky, row => Assert.False(row.IsSelected, row.Target.Id));
        Assert.Contains(group.Items, i => i.Target.RiskLevel != CleanupRiskLevel.Risky && i.Target.Kind != CleanupKind.Defragmentation && i.IsSelected);

        group.ToggleSelectionCommand.Execute(null);
        Assert.All(risky, row => Assert.False(row.IsSelected, row.Target.Id));
    }

    [Fact]
    public void SelectAllExceptRisky_replaces_a_hand_made_tick_on_a_red_row()
    {
        var viewModel = Create(CreateSettings());
        var risky = viewModel.Items.First(i => i.Target.DefaultVisible && i.Target.RiskLevel == CleanupRiskLevel.Risky);
        risky.IsSelected = true;

        viewModel.SelectAllExceptRiskyCommand.Execute(null);

        Assert.False(risky.IsSelected);
    }

    [Fact]
    public void SelectNone_clears_every_tick_and_the_totals()
    {
        var viewModel = Create(CreateSettings());
        Assert.Contains(viewModel.Items, i => i.IsSelected);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.SelectNoneCommand.Execute(null);

        Assert.DoesNotContain(viewModel.Items, i => i.IsSelected);
        Assert.Equal(0, viewModel.SelectedBytes);
        Assert.False(viewModel.CanClean);
        Assert.Contains(nameof(CleanupViewModel.SelectedBytes), changed);
    }

    [Fact]
    public void SelectNone_offers_saving_the_selection_as_a_profile()
    {
        var viewModel = Create(CreateSettings());

        viewModel.SelectNoneCommand.Execute(null);

        Assert.True(viewModel.IsSelectionModified);
    }
}
