using System.Windows;
using System.Windows.Automation;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// In a narrow window the uninstaller button keeps only its icon (the label is hidden so the filter chips stay on the
    /// search row). While an uninstall runs, its progress must still reach the user: the tooltip and the accessible name
    /// carry "Deinstallation 40 %", and at rest they are back to the plain title.
    /// </summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Toolbar_uninstaller_button_tells_the_run_progress_without_its_label(string language)
    {
        string? runningTip = null;
        string? runningName = null;
        string? restingTip = null;
        string? restingName = null;
        var labelShown = true;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            viewModel.IsUninstallRunning = true;
            viewModel.UninstallRunPercent = 40;

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            var button = window.Toolbar.ToolbarUninstallerButton;
            WpfHarness.RenderWindow(window, $"main-uninstall-running-narrow-{language}", (int)window.MinWidth, (int)window.MinHeight);

            Assert.True(button.ActualWidth > 0, "the uninstaller button was not laid out");
            labelShown = window.Toolbar.ToolbarUninstallerLabel.Visibility == Visibility.Visible;
            runningTip = button.ToolTip as string;
            runningName = AutomationProperties.GetName(button);

            viewModel.IsUninstallRunning = false;
            restingTip = button.ToolTip as string;
            restingName = AutomationProperties.GetName(button);
        });

        Assert.False(labelShown, "the label was meant to stay hidden at the minimum width");
        Assert.Contains("40", runningTip);
        Assert.Contains("40", runningName);
        Assert.DoesNotContain("40", restingTip);
        Assert.DoesNotContain("40", restingName);
    }
}
