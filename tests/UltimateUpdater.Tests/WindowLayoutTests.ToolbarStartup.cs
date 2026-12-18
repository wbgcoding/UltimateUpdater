using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Models;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The Autostart button sits right of the uninstaller button on the same row, shows its label from the wider threshold
    /// only, and the filter chips stay on the search row at every width.
    /// </summary>
    [Theory]
    [InlineData("en", 1100)]
    [InlineData("en", 1240)]
    [InlineData("en", 1400)]
    [InlineData("de", 1100)]
    [InlineData("de", 1240)]
    [InlineData("de", 1400)]
    public void Startup_toolbar_button_sits_right_of_the_uninstaller_and_keeps_the_chips_on_the_search_row(string language, int windowWidth)
    {
        RenderResult? result = null;
        var off = new List<string>();
        object? startupLabel = null;
        object? uninstallerLabel = null;
        double startupX = 0, uninstallerX = 0, rowDelta = 0, heightDelta = 0;
        string? tooltip = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            // the failure chip is the widest case: it only exists while it has something to show
            viewModel.Updates[0].InstallState = RowInstallState.NeedsManualWork;

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            var startup = (System.Windows.Controls.Button)window.Toolbar.ToolbarStartupButton;
            var uninstaller = (System.Windows.Controls.Button)window.Toolbar.ToolbarUninstallerButton;

            // The harness renders the content detached from the window, so the window never has a width of its own: the labels are set the way the window would for this width.
            var (showUninstaller, showStartup) = MainWindow.ToolbarLabelsShownAt(windowWidth);
            window.Toolbar.ToolbarUninstallerLabel.Text = showUninstaller ? viewModel.ToolbarUninstallerText : string.Empty;
            window.Toolbar.ToolbarUninstallerLabel.Visibility = showUninstaller ? Visibility.Visible : Visibility.Collapsed;
            window.Toolbar.ToolbarStartupLabel.Text = showStartup ? viewModel.Loc["StartupTitle"] : string.Empty;
            window.Toolbar.ToolbarStartupLabel.Visibility = showStartup ? Visibility.Visible : Visibility.Collapsed;
            result = WpfHarness.RenderWindow(window, $"main-startup-button-{language}-{windowWidth}", windowWidth, 700);

            startupX = startup.TranslatePoint(default, content).X;
            uninstallerX = uninstaller.TranslatePoint(default, content).X;
            rowDelta = Math.Abs(
                (startup.TranslatePoint(default, content).Y + startup.ActualHeight / 2)
                - (uninstaller.TranslatePoint(default, content).Y + uninstaller.ActualHeight / 2));
            startupLabel = window.Toolbar.ToolbarStartupLabel.Text;
            heightDelta = Math.Abs(startup.ActualHeight - uninstaller.ActualHeight);
            uninstallerLabel = window.Toolbar.ToolbarUninstallerLabel.Text;
            tooltip = startup.ToolTip?.ToString();
            Assert.True(startup.ActualWidth > 0, "the Startup button is not shown");

            var panel = FindByName<WrapPanel>(content, "ToolbarWrapPanel")!;
            var search = FindByName<FrameworkElement>(content, "SearchBox")!;
            var searchMid = search.TranslatePoint(default, panel).Y + search.ActualHeight / 2;
            foreach (var name in FilterChipNames)
            {
                var chip = FindByName<FrameworkElement>(content, name)!;
                var mid = chip.TranslatePoint(default, panel).Y + chip.ActualHeight / 2;
                if (chip.ActualWidth <= 0 || Math.Abs(mid - searchMid) > 8)
                    off.Add($"{name} (mid {mid:0.#} vs search {searchMid:0.#})");
            }
        });

        AssertRendered(result);
        Assert.True(startupX > uninstallerX, $"[{language} {windowWidth}] Startup x {startupX:0} is not right of the uninstaller x {uninstallerX:0}");
        Assert.True(rowDelta < 8, $"[{language} {windowWidth}] the two buttons are {rowDelta:0.#} px apart vertically");
        Assert.True(heightDelta < 0.5, $"[{language} {windowWidth}] the Startup button is {heightDelta:0.#} px taller or shorter than the uninstaller button");
        Assert.Contains("Ctrl+T", tooltip);
        Assert.Equal(windowWidth >= MainWindow.StartupLabelMinWidth, startupLabel is string { Length: > 0 });
        Assert.Equal(windowWidth >= MainWindow.UninstallerLabelMinWidth, uninstallerLabel is string { Length: > 0 });

        Assert.True(off.Count == 0, $"[{language} {windowWidth}] chips off the search row: {string.Join("; ", off)}");
    }

    /// <summary>The Startup label needs more room than the uninstaller's: each shows from its own width, never before.</summary>
    [Theory]
    [InlineData(860, false, false)]
    [InlineData(1099, false, false)]
    [InlineData(1100, true, false)]
    [InlineData(1239, true, false)]
    [InlineData(1240, true, true)]
    [InlineData(1400, true, true)]
    public void Toolbar_labels_show_from_their_own_width(double width, bool uninstaller, bool startup)
    {
        Assert.Equal((uninstaller, startup), MainWindow.ToolbarLabelsShownAt(width));
    }
}
