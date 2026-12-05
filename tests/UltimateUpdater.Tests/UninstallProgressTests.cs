using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

/// <summary>The progress window's content: how far the run is, what it says, what survives the window being closed.</summary>
[Collection("UiLanguage")]
public class UninstallProgressTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static UninstallRowViewModel Row(UninstallerViewModel viewModel, string name) =>
        viewModel.AllRows.Single(row => row.Name == name);

    /// <summary>Updates reach the view model through its context, so a check right after a release polls instead of reading once.</summary>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow + Patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "the condition never held");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task The_run_reports_the_current_program_the_percent_and_at_the_end_the_result()
    {
        var (vm, backend) = await LoadedAsync(Listing("Broken"), Listing("Fine"));
        var inBroken = new TaskCompletionSource();
        var releaseBroken = new TaskCompletionSource();
        backend.Gone = entry => entry.Name != "Broken";
        backend.Handler = async (entry, _) =>
        {
            if (entry.Name != "Broken")
                return new UninstallExecutionResult(0);

            inBroken.TrySetResult();
            await releaseBroken.Task;
            return new UninstallExecutionResult(1, "the tool said no");
        };
        vm.Confirm = _ => true;
        Row(vm, "Broken").IsSelected = true;
        Row(vm, "Fine").IsSelected = true;

        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await inBroken.Task.WaitAsync(Patience);
        var progress = vm.Progress!;
        await WaitForAsync(() => progress.CurrentName == "Broken");

        Assert.Equal(2, progress.Total);
        Assert.Equal(0, progress.Percent);
        Assert.Equal("Uninstalling Broken (1/2)", progress.HeaderText);
        Assert.True(progress.IsRunning);
        Assert.False(progress.IsIndeterminate);

        releaseBroken.SetResult();
        await run.WaitAsync(Patience);

        Assert.Equal(100, progress.Percent);
        Assert.Equal(1, progress.RemovedCount);
        Assert.Equal(1, progress.FailedCount);
        Assert.False(progress.IsRunning);
        Assert.Equal("Done: 1 removed, 1 failed", progress.HeaderText);
        Assert.Equal("the tool said no", Row(vm, "Broken").ResultDetail);
        Assert.True(Row(vm, "Broken").HasResultDetail);
        Assert.False(Row(vm, "Fine").HasResultDetail);
        Assert.Equal("Failed", Row(vm, "Broken").StateShortText);
        Assert.Equal(Wpf.Ui.Controls.SymbolRegular.CheckmarkCircle24, Row(vm, "Fine").StateSymbol);
    }

    [Fact]
    public async Task The_restore_point_step_shows_a_bar_without_a_figure_and_a_restart_is_named()
    {
        var (vm, backend) = await LoadedAsync(Listing("Reboot"));
        var inRestorePoint = new TaskCompletionSource();
        var release = new TaskCompletionSource<UninstallRestorePointResult>();
        backend.BackupMode = UninstallBackupMode.Always;
        backend.RestorePointAsync = _ =>
        {
            inRestorePoint.TrySetResult();
            return release.Task;
        };
        backend.Handler = (_, _) => Task.FromResult(new UninstallExecutionResult(3010));
        backend.Gone = _ => true;
        vm.Confirm = _ => true;
        Row(vm, "Reboot").IsSelected = true;

        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await inRestorePoint.Task.WaitAsync(Patience);
        var progress = vm.Progress!;

        Assert.True(progress.IsIndeterminate);
        Assert.Equal("Getting ready…", progress.HeaderText);

        release.SetResult(new UninstallRestorePointResult(UninstallRestorePointOutcome.Created));
        await run.WaitAsync(Patience);

        Assert.True(progress.NeedsRestart);
        Assert.Equal("Restart needed: Reboot", progress.NeedsRestartText);
        Assert.Equal(1, progress.RemovedCount);
    }

    [Fact]
    public async Task Stop_is_the_uninstallers_and_the_header_says_so_until_the_run_ends()
    {
        var (vm, backend) = await LoadedAsync(Listing("First"), Listing("Second"));
        var inFirst = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        backend.Handler = async (_, _) =>
        {
            inFirst.TrySetResult();
            await release.Task;
            return new UninstallExecutionResult(0);
        };
        vm.Confirm = _ => true;
        Row(vm, "First").IsSelected = true;
        Row(vm, "Second").IsSelected = true;
        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await inFirst.Task.WaitAsync(Patience);
        var progress = vm.Progress!;

        progress.Owner.StopCommand.Execute(null);

        Assert.True(progress.IsStopping);
        Assert.Equal("Stopping after the current removal…", progress.HeaderText);

        release.SetResult();
        await run.WaitAsync(Patience);

        Assert.Equal(1, progress.NotStartedCount);
        Assert.Equal("Stopped: 1 removed, 0 failed, 1 not started", progress.HeaderText);
    }

    [Fact]
    public async Task Showing_the_progress_again_hands_out_the_same_object_and_the_run_does_not_wait_for_a_window()
    {
        var (vm, backend) = await LoadedAsync(Listing("Slow"));
        var inSlow = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var requested = new List<UninstallProgressViewModel>();
        vm.ProgressRequested = requested.Add;
        backend.Handler = async (_, _) =>
        {
            inSlow.TrySetResult();
            await release.Task;
            return new UninstallExecutionResult(0);
        };
        vm.Confirm = _ => true;
        Row(vm, "Slow").IsSelected = true;
        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await inSlow.Task.WaitAsync(Patience);

        // The window was closed mid-run: nothing listens, the run goes on, and the button asks for it again.
        Assert.True(vm.HasPendingProgress);
        vm.ShowProgressCommand.Execute(null);

        Assert.Equal(2, requested.Count);
        Assert.Same(requested[0], requested[1]);
        Assert.Same(vm.Progress, requested[0]);
        Assert.False(run.IsCompleted);

        release.SetResult();
        await run.WaitAsync(Patience);

        Assert.False(vm.HasPendingProgress);
    }

    [Fact]
    public async Task A_refused_confirmation_opens_no_progress_and_a_new_run_replaces_the_old_one()
    {
        var (vm, _) = await LoadedAsync(Listing("A"), Listing("B"));
        var requested = new List<UninstallProgressViewModel>();
        vm.ProgressRequested = requested.Add;
        vm.Confirm = _ => false;
        Row(vm, "A").IsSelected = true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Null(vm.Progress);
        Assert.Empty(requested);

        vm.Confirm = _ => true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        var first = vm.Progress;
        Row(vm, "B").IsSelected = true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.NotSame(first, vm.Progress);
        Assert.Equal(2, requested.Count);
        Assert.Equal(1, vm.Progress!.Total);
    }
}
