using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The header box of a group whose rows the box itself can never tick (a drive optimisation row is
/// swept in only by its own tick): it must still be clearable once such a row is ticked, and disabled while
/// there is nothing it could do.</summary>
public partial class CleanupViewModelTests
{
    [Fact]
    public void A_group_with_only_a_row_outside_the_toggle_has_a_disabled_header_while_nothing_is_ticked()
    {
        var viewModel = CreateWithTargets(DefragTarget("D"));
        var group = viewModel.Groups.Single(g => g.Key == CleanupGroupKey.SystemRepair);

        Assert.False(group.IsSelected);
        Assert.False(group.ToggleSelectionCommand.CanExecute(null));
    }

    [Fact]
    public void The_header_of_a_group_whose_only_ticked_row_is_outside_the_toggle_clears_that_row()
    {
        var viewModel = CreateWithTargets(DefragTarget("D"));
        var group = viewModel.Groups.Single(g => g.Key == CleanupGroupKey.SystemRepair);
        var row = Assert.Single(group.Items);
        var raised = new List<bool>();
        group.ToggleSelectionCommand.CanExecuteChanged += (_, _) => raised.Add(group.ToggleSelectionCommand.CanExecute(null));

        row.IsSelected = true;

        Assert.Null(group.IsSelected);
        Assert.True(group.ToggleSelectionCommand.CanExecute(null));
        Assert.Contains(true, raised);

        group.ToggleSelectionCommand.Execute(null);

        Assert.False(row.IsSelected);
        Assert.False(group.IsSelected);
        Assert.False(group.ToggleSelectionCommand.CanExecute(null));
    }
}
