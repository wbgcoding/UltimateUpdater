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
            shown.Where(i => i.Target.RiskLevel != CleanupRiskLevel.Risky && i.Target.Kind is not (CleanupKind.Defragmentation or CleanupKind.HibernationInfo)),
            i => Assert.True(i.IsSelected, i.Target.Id));
        Assert.All(shown.Where(i => i.Target.Kind == CleanupKind.HibernationInfo), i => Assert.False(i.IsSelected, i.Target.Id));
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
