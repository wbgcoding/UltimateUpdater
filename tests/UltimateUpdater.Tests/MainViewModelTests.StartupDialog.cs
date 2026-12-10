namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    /// <summary>The toolbar button and Ctrl+T have a command, and the view model the window opens on is wired to the uninstaller and the Settings card.</summary>
    [Fact]
    public void The_startup_window_opens_on_a_view_model_wired_to_the_uninstaller_and_settings()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreatePrescanRig(settingOn: false, allowed: false, mock: true);
            Assert.NotNull(rig.ViewModel.ShowStartupManagerCommand);
            Assert.True(rig.ViewModel.ShowStartupManagerCommand.CanExecute(null));

            var model = rig.ViewModel.EnsureStartupViewModel();
            try
            {
                Assert.NotNull(model.UninstallRequested);
                Assert.NotNull(model.OpenSettingsRequested);
                Assert.Equal(3, model.Sections.Count);
            }
            finally
            {
                model.Dispose();
            }
        });
    }

    /// <summary>Every open builds its own view model (the window disposes it), so a reopened window never lists a stale state.</summary>
    [Fact]
    public void Each_startup_window_gets_its_own_view_model()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreatePrescanRig(settingOn: false, allowed: false, mock: true);
            var first = rig.ViewModel.EnsureStartupViewModel();
            var second = rig.ViewModel.EnsureStartupViewModel();
            try
            {
                Assert.NotSame(first, second);
            }
            finally
            {
                first.Dispose();
                second.Dispose();
            }
        });
    }
}
