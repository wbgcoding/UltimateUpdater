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

    /// <summary>A loaded uninstaller whose one program ("Reboot") ends waiting for a restart; the run is not started yet.</summary>
    private static async Task<(UninstallerViewModel ViewModel, UninstallerViewModelTests.FakeBackend Backend)> RestartSetupAsync(bool wired, List<string>? requests = null)
    {
        var (vm, backend) = await LoadedAsync(Listing("Reboot"));
        backend.Handler = (_, _) => Task.FromResult(new UninstallExecutionResult(3010));
        backend.Gone = _ => true;
        vm.Confirm = _ => true;
        if (wired)
        {
            vm.RestartRequest = reason =>
            {
                requests?.Add(reason);
                return Task.CompletedTask;
            };
        }

        Row(vm, "Reboot").IsSelected = true;
        return (vm, backend);
    }

    [Fact]
    public async Task Restart_buttons_show_only_after_the_run_with_a_restart_row_and_a_wired_request()
    {
        var (unwired, _) = await RestartSetupAsync(wired: false);
        await unwired.UninstallSelectedCommand.ExecuteAsync(null);
        Assert.True(unwired.Progress!.NeedsRestart);
        Assert.False(unwired.Progress.CanRequestRestart);

        var (vm, backend) = await RestartSetupAsync(wired: true);
        var inRun = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        backend.Handler = async (_, _) =>
        {
            inRun.TrySetResult();
            await release.Task;
            return new UninstallExecutionResult(3010);
        };
        var run = vm.UninstallSelectedCommand.ExecuteAsync(null);
        await inRun.Task.WaitAsync(Patience);
        Assert.False(vm.Progress!.CanRequestRestart);

        release.SetResult();
        await run.WaitAsync(Patience);
        Assert.True(vm.Progress.CanRequestRestart);

        var (plain, plainBackend) = await RestartSetupAsync(wired: true);
        plainBackend.Handler = (_, _) => Task.FromResult(new UninstallExecutionResult(0));
        await plain.UninstallSelectedCommand.ExecuteAsync(null);
        Assert.False(plain.Progress!.NeedsRestart);
        Assert.False(plain.Progress.CanRequestRestart);
    }

    [Fact]
    public async Task Restart_now_calls_the_request_once_and_never_shutdown()
    {
        var requests = new List<string>();
        var (vm, _) = await RestartSetupAsync(wired: true, requests);
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        var progress = vm.Progress!;

        // Nothing is asked just because the panel is up.
        Assert.Empty(requests);

        await progress.RestartNowCommand.ExecuteAsync(null);

        Assert.Equal(["Reboot"], requests);

        // A cancel in the countdown window changes nothing: the panel stays for another try.
        Assert.True(progress.CanRequestRestart);
    }

    [Fact]
    public async Task A_failing_restart_request_is_logged_and_does_not_throw()
    {
        var (vm, _) = await RestartSetupAsync(wired: true);
        vm.RestartRequest = _ => throw new InvalidOperationException("no window");
        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        await vm.Progress!.RestartNowCommand.ExecuteAsync(null);

        Assert.True(vm.Progress.CanRequestRestart);
    }

    [Fact]
    public async Task Later_hides_the_panel()
    {
        var requests = new List<string>();
        var (vm, _) = await RestartSetupAsync(wired: true, requests);
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        var progress = vm.Progress!;
        var changed = new List<string?>();
        progress.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        progress.RestartLaterCommand.Execute(null);

        Assert.False(progress.CanRequestRestart);
        Assert.True(progress.NeedsRestart);
        Assert.Contains(nameof(UninstallProgressViewModel.CanRequestRestart), changed);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Restart_stays_hidden_while_leftovers_wait_for_an_answer()
    {
        // Only a removed program is searched for leftovers; the one that waits for a restart is not.
        var (vm, backend) = await LoadedAsync(Listing("Reboot"), Listing("Plain"));
        backend.Handler = (entry, _) => Task.FromResult(new UninstallExecutionResult(entry.Name == "Reboot" ? 3010 : 0));
        backend.Gone = _ => true;
        backend.Leftovers = UninstallerLeftoversTests.TwoItemsFor("Plain");
        vm.RestartRequest = _ => Task.CompletedTask;
        vm.Confirm = _ => true;
        Row(vm, "Reboot").IsSelected = true;
        Row(vm, "Plain").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        if (vm.LeftoverTask is { } scan)
            await scan.WaitAsync(Patience);
        var progress = vm.Progress!;

        Assert.True(vm.HasLeftovers);
        Assert.True(progress.NeedsRestart);
        Assert.False(progress.CanRequestRestart);

        vm.KeepLeftoversCommand.Execute(null);

        Assert.False(vm.HasLeftovers);
        Assert.True(progress.CanRequestRestart);
    }
}
