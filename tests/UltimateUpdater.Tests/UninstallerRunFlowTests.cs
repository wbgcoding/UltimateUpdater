using UltimateUpdater.Models.Settings;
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

    [Fact]
    public async Task A_listing_that_arrives_during_a_run_is_merged_after_it_and_the_summary_follows()
    {
        var (vm, backend) = await LoadedAsync(Listing("Gone"), Listing("Stays"));
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        backend.Gone = entry => entry.Name == "Gone";
        backend.Handler = async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;
            return new UninstallExecutionResult(0);
        };
        vm.Confirm = (_, _, _) => true;
        Row(vm, "Gone").IsSelected = true;
        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(Patience);

        // The fresh read no longer lists the removed program and brings a new one.
        vm.MergeListings([Listing("Stays"), Listing("Newcomer")]);
        Assert.DoesNotContain(vm.AllRows, row => row.Name == "Newcomer");

        var summaryRaised = new List<string?>();
        vm.PropertyChanged += (_, e) => summaryRaised.Add(e.PropertyName);
        release.SetResult();
        await run.WaitAsync(Patience);

        Assert.Contains(vm.AllRows, row => row.Name == "Newcomer");
        Assert.DoesNotContain(vm.AllRows, row => row.Name == "Gone");
        Assert.Contains(nameof(UninstallerViewModel.SummaryText), summaryRaised);
        Assert.Equal("0 removed, 0 failed, 0 leftovers removed", vm.SummaryText);
    }

    [Fact]
    public async Task A_merge_outside_a_run_raises_the_summary()
    {
        var (vm, _) = await LoadedAsync(Listing("A"));
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.MergeListings([Listing("A"), Listing("B")]);

        Assert.Contains(nameof(UninstallerViewModel.SummaryText), raised);
    }

    [Fact]
    public async Task Ticking_changes_nothing_while_the_leftover_scan_or_removal_is_working()
    {
        var (vm, backend) = await LoadedAsync(Listing("Gone"), Listing("Other"));
        var scanTicked = new List<bool>();
        var removeTicked = new List<bool>();
        backend.Leftovers = removed =>
        {
            Assert.True(vm.IsScanningLeftovers);
            vm.ClickRow(Row(vm, "Other"), vm.ActiveSection.Rows, extendRange: false);
            vm.SelectAllCommand.Execute(null);
            scanTicked.Add(Row(vm, "Other").IsSelected);
            return [new UninstallLeftoverGroup(removed[0], [new LeftoverItem(
                LeftoverKind.Folder, LeftoverLane.User, @"C:\x\Gone", "Gone", true, 10)])];
        };
        backend.RemoveLeftovers = groups =>
        {
            Assert.True(vm.IsRemovingLeftovers);
            vm.ClickRow(Row(vm, "Other"), vm.ActiveSection.Rows, extendRange: false);
            removeTicked.Add(Row(vm, "Other").IsSelected);
            return Task.FromResult(new UninstallLeftoverResult(1, 0, 10));
        };
        backend.Gone = entry => entry.Name == "Gone";
        vm.Confirm = (_, _, _) => true;
        Row(vm, "Gone").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        await vm.RemoveLeftoversCommand.ExecuteAsync(null);

        Assert.Equal([false], scanTicked);
        Assert.Equal([false], removeTicked);

        vm.ClickRow(Row(vm, "Other"), vm.ActiveSection.Rows, extendRange: false);
        Assert.True(Row(vm, "Other").IsSelected);
    }

    [Fact]
    public async Task Stop_during_the_restore_point_ends_the_run_and_removes_nothing()
    {
        var (vm, backend) = await LoadedAsync(Listing("A"), Listing("B"));
        var making = new TaskCompletionSource();
        backend.BackupMode = UninstallBackupMode.Always;
        backend.RestorePointAsync = async token =>
        {
            making.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new UninstallRestorePointResult(UninstallRestorePointOutcome.Created);
        };
        vm.Confirm = (_, _, _) => true;
        vm.SelectAllCommand.Execute(null);
        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await making.Task.WaitAsync(Patience);
        Assert.True(vm.IsRunning);

        vm.StopCommand.Execute(null);
        await run.WaitAsync(Patience);

        Assert.Empty(backend.Started);
        Assert.False(vm.IsRunning);
        Assert.False(vm.IsStopping);
        Assert.All(vm.AllRows, row => Assert.Equal(UninstallRowState.Idle, row.State));
        Assert.False(vm.HasSummary);
    }
}
