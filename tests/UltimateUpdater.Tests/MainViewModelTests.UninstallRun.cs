using UltimateUpdater.Services.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    /// <summary>The toolbar shows the uninstall run, with its window closed, as a word with the percent and as a block for a self-update.</summary>
    [Fact]
    public void The_toolbar_follows_an_uninstall_run_with_its_percent_and_holds_the_self_update_back()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreatePrescanRig(settingOn: false, allowed: false, mock: false);
            var viewModel = rig.ViewModel;
            var backend = new FakeBackend(Listing("First"), Listing("Second"));
            var gate = new TaskCompletionSource();
            var inFirst = new TaskCompletionSource();
            backend.Gone = _ => true;
            backend.Handler = async (entry, _) =>
            {
                if (entry.Name == "First")
                {
                    inFirst.TrySetResult();
                    await gate.Task;
                }

                return new UninstallExecutionResult(0);
            };
            viewModel.UninstallerBackendOverride = () => backend;
            var uninstaller = viewModel.EnsureUninstallerViewModel();
            uninstaller.ProgressRequested = _ => { };
            uninstaller.Confirm = _ => true;
            RunPumped(uninstaller.LoadAsync());
            foreach (var row in uninstaller.AllRows)
                row.IsSelected = true;

            Assert.False(viewModel.IsUninstallRunning);
            Assert.Equal("Uninstall", viewModel.ToolbarUninstallerText);

            var run = uninstaller.UninstallSelectedCommand.ExecuteAsync(null);
            while (!inFirst.Task.IsCompleted)
                Pump(Task.Delay(20));

            Assert.True(viewModel.IsUninstallRunning);
            Assert.Equal("Uninstalling 0 %", viewModel.ToolbarUninstallerText);
            Assert.False(viewModel.InstallSelfUpdateCommand.CanExecute(null));

            gate.SetResult();
            RunPumped(run);

            Assert.False(viewModel.IsUninstallRunning);
            Assert.Equal("Uninstall", viewModel.ToolbarUninstallerText);
            Assert.True(viewModel.InstallSelfUpdateCommand.CanExecute(null));
        });
    }
}
