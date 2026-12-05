using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

/// <summary>The flow around an uninstall run: what stays tickable afterwards, when the window counts as busy, how a closing app or Stop ends the run.</summary>
[Collection("UiLanguage")]
public class UninstallerRunFlowTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static UninstallRowViewModel Row(UninstallerViewModel viewModel, string name) =>
        viewModel.AllRows.Single(row => row.Name == name);

    [Fact]
    public async Task A_removed_row_cannot_be_ticked_again_by_a_click_nor_reset_by_the_next_run()
    {
        var (vm, backend) = await LoadedAsync(Listing("Gone"), Listing("Stays"));
        backend.Gone = entry => entry.Name == "Gone";
        vm.Confirm = (_, _, _) => true;
        Row(vm, "Gone").IsSelected = true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        Assert.Equal(UninstallRowState.Removed, Row(vm, "Gone").State);

        vm.ClickRow(Row(vm, "Gone"), vm.ActiveSection.Rows, extendRange: false);

        Assert.False(Row(vm, "Gone").IsSelected);
        Assert.False(Row(vm, "Gone").Selectable);
        Assert.Equal(string.Empty, Row(vm, "Gone").InfoText);
        Assert.Equal(string.Empty, Row(vm, "Gone").RowTooltip);
        Assert.False(Row(vm, "Gone").IsLocked);

        Row(vm, "Stays").IsSelected = true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal(UninstallRowState.Removed, Row(vm, "Gone").State);
        Assert.Equal(["Gone", "Stays"], backend.Started.Order());
    }

    [Fact]
    public async Task A_row_that_needs_a_restart_is_not_tickable_either_and_select_all_skips_removed_rows()
    {
        var (vm, backend) = await LoadedAsync(Listing("Reboot"), Listing("Other"));
        backend.Handler = (entry, _) => Task.FromResult(new UninstallExecutionResult(entry.Name == "Reboot" ? 3010 : 0));
        backend.Gone = entry => entry.Name != "Other";
        vm.Confirm = (_, _, _) => true;
        Row(vm, "Reboot").IsSelected = true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        Assert.Equal(UninstallRowState.NeedsRestart, Row(vm, "Reboot").State);

        vm.SelectAllCommand.Execute(null);

        Assert.False(Row(vm, "Reboot").IsSelected);
        Assert.True(Row(vm, "Other").IsSelected);
    }

    [Fact]
    public async Task The_window_stays_busy_from_the_end_of_the_removals_until_the_leftover_scan_is_over()
    {
        var (vm, backend) = await LoadedAsync(Listing("A"));
        var gate = new TaskCompletionSource();
        var saving = new TaskCompletionSource();
        var busyAtScan = new List<bool>();
        var baseline = backend.Saved.Count;
        backend.OnSave = () => saving.TrySetResult();
        backend.SaveGate = gate.Task;
        backend.Leftovers = _ =>
        {
            busyAtScan.Add(vm.IsBusy);
            return [];
        };
        vm.Confirm = (_, _, _) => true;
        Row(vm, "A").IsSelected = true;

        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await saving.Task.WaitAsync(Patience);

        // The removals are over and the cache is being saved: the run flag is down, the window is still busy.
        Assert.False(vm.IsRunning);
        Assert.True(vm.IsBusy);
        Assert.Equal(baseline + 1, backend.Saved.Count);

        gate.SetResult();
        await run.WaitAsync(Patience);

        Assert.Equal([true], busyAtScan);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsFinishing);
    }

    [Fact]
    public async Task Discarding_the_view_model_during_a_run_cancels_the_run_token()
    {
        var (vm, backend) = await LoadedAsync(Listing("Slow"));
        var started = new TaskCompletionSource();
        CancellationToken seen = default;
        backend.Handler = async (_, token) =>
        {
            seen = token;
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token).ContinueWith(_ => { });
            return new UninstallExecutionResult(1);
        };
        vm.Confirm = (_, _, _) => true;
        Row(vm, "Slow").IsSelected = true;
        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(Patience);
        Assert.False(seen.IsCancellationRequested);

        vm.Discard();

        Assert.True(seen.IsCancellationRequested);
        await run.WaitAsync(Patience);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Ending_the_run_waits_for_it_but_never_longer_than_the_cap()
    {
        var (vm, backend) = await LoadedAsync(Listing("Stuck"));
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        backend.Handler = async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;
            return new UninstallExecutionResult(0);
        };
        vm.Confirm = (_, _, _) => true;
        Row(vm, "Stuck").IsSelected = true;
        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(Patience);

        // A tool that ignores the cancel: the wait ends at the cap, the run is still going.
        await vm.EndRunAsync(TimeSpan.FromMilliseconds(100)).WaitAsync(Patience);

        Assert.False(run.IsCompleted);
        Assert.True(vm.IsBusy);
        release.SetResult();
        await run.WaitAsync(Patience);
    }
}
