using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

public partial class UninstallerViewModelTests
{
    private const string ChangeSetup = @"C:\Program Files\Alpha\setup.exe";

    private static UninstallPlan ChangePlanFor(UninstallMethod method) => new()
    {
        Method = method, Executable = ChangeSetup, Arguments = ["/modify"], Interactive = true,
    };

    [Fact]
    public async Task Change_runs_one_plan_without_a_restore_point_or_history_line()
    {
        var listing = Listing("Alpha");
        listing = listing with { Entry = listing.Entry with { ModifyPath = $"\"{ChangeSetup}\" /modify" } };
        var (vm, backend) = await LoadedAsync(listing);
        backend.BackupMode = UninstallBackupMode.Always;
        var asked = new List<string>();
        var started = new List<UninstallPlan>();
        vm.RowActions.PlanChange = _ => ChangePlanFor(UninstallMethod.Change);
        vm.ConfirmChange = (row, method, executable) =>
        {
            asked.Add($"{row.Name}:{method}:{executable}");
            return true;
        };
        vm.RowActions.RunChange = (plan, _) =>
        {
            started.Add(plan);
            return Task.FromResult(true);
        };

        var row = Row(vm, "Alpha");
        Assert.False(vm.ShowsChangeButton);
        row.IsSelected = true;
        Assert.True(vm.ShowsChangeButton);
        Assert.False(vm.ShowsRepairButton);

        await vm.ChangeSelectedCommand.ExecuteAsync(null);

        Assert.Equal([$"Alpha:Change:{ChangeSetup}"], asked);
        Assert.Equal(UninstallMethod.Change, Assert.Single(started).Method);
        Assert.Equal(0, backend.RestorePointCalls);
        Assert.Empty(backend.Recorded);
        Assert.Empty(backend.Started);
        Assert.Null(vm.Progress);
        Assert.False(vm.IsChanging);
        Assert.Equal(UninstallRowState.Idle, row.State);
        Assert.Equal(string.Empty, vm.SelectionNote);
    }

    [Fact]
    public async Task A_declined_confirmation_starts_nothing_and_a_failed_start_says_so()
    {
        var listing = Listing("Alpha");
        listing = listing with { Entry = listing.Entry with { ModifyPath = $"\"{ChangeSetup}\" /modify" } };
        var (vm, _) = await LoadedAsync(listing);
        var started = 0;
        vm.RowActions.PlanChange = _ => ChangePlanFor(UninstallMethod.Change);
        vm.RowActions.RunChange = (_, _) =>
        {
            started++;
            return Task.FromResult(false);
        };
        Row(vm, "Alpha").IsSelected = true;

        vm.ConfirmChange = (_, _, _) => false;
        await vm.ChangeSelectedCommand.ExecuteAsync(null);
        Assert.Equal(0, started);

        vm.ConfirmChange = (_, _, _) => true;
        await vm.ChangeSelectedCommand.ExecuteAsync(null);
        Assert.Equal(1, started);
        Assert.Contains("Alpha", vm.SelectionNote);
        Assert.False(vm.IsChanging);
    }

    [Fact]
    public async Task An_unverified_row_of_the_saved_listing_starts_no_change_and_offers_none()
    {
        var listing = Listing("Alpha");
        listing = listing with { Entry = listing.Entry with { ModifyPath = $"\"{ChangeSetup}\" /modify" } };
        var (vm, _) = await LoadedAsync(listing);
        var started = 0;
        vm.RowActions.PlanChange = _ => ChangePlanFor(UninstallMethod.Change);
        vm.ConfirmChange = (_, _, _) => true;
        vm.RowActions.RunChange = (_, _) =>
        {
            started++;
            return Task.FromResult(true);
        };
        var row = Row(vm, "Alpha");
        row.IsSelected = true;
        Assert.True(vm.ShowsChangeButton);
        Assert.True(row.HasChangePlan);

        row.AsUnverified();

        Assert.False(row.HasChangePlan);
        Assert.False(vm.ShowsChangeButton);
        await vm.ChangeOrRepairAsync(row, UninstallMethod.Change);
        Assert.Equal(0, started);

        row.MarkVerified();
        Assert.True(row.HasChangePlan);
        await vm.ChangeOrRepairAsync(row, UninstallMethod.Change);
        Assert.Equal(1, started);
    }

    [Fact]
    public async Task Work_that_starts_while_the_confirmation_is_open_stops_the_change()
    {
        var listing = Listing("Alpha");
        listing = listing with { Entry = listing.Entry with { ModifyPath = $"\"{ChangeSetup}\" /modify" } };
        var (vm, _) = await LoadedAsync(listing);
        var started = 0;
        vm.RowActions.PlanChange = _ => ChangePlanFor(UninstallMethod.Change);
        vm.RowActions.RunChange = (_, _) =>
        {
            started++;
            return Task.FromResult(true);
        };
        vm.ConfirmChange = (_, _, _) =>
        {
            // Another job takes the window while the dialog is up.
            vm.IsScanningLeftovers = true;
            return true;
        };

        await vm.ChangeOrRepairAsync(Row(vm, "Alpha"), UninstallMethod.Change);

        Assert.Equal(0, started);
        Assert.False(vm.IsChanging);
    }

    [Fact]
    public async Task Several_ticked_rows_offer_neither_repair_nor_change()
    {
        var one = Listing("Alpha");
        var two = Listing("Beta");
        one = one with { Entry = one.Entry with { ModifyPath = $"\"{ChangeSetup}\"" } };
        two = two with { Entry = two.Entry with { ModifyPath = $"\"{ChangeSetup}\"" } };
        var (vm, _) = await LoadedAsync(one, two);
        vm.RowActions.PlanChange = _ => ChangePlanFor(UninstallMethod.Change);

        Row(vm, "Alpha").IsSelected = true;
        Assert.True(vm.ShowsChangeButton);
        Row(vm, "Beta").IsSelected = true;
        Assert.False(vm.ShowsChangeButton);
        Assert.False(vm.ShowsRepairButton);
    }
}
