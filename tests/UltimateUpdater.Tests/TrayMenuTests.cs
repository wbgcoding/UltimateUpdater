using System.Windows.Controls;

namespace UltimateUpdater.Tests;

/// <summary>The tray menu: a count line on top, the windows below, and never an install entry.</summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public sealed class TrayMenuTests
{
    private static string Text(string key) => LocalizationService.Instance[key];

    [Fact]
    public void Tray_menu_lists_the_windows_and_no_install_entry()
    {
        WpfHarness.OnUiThread(() =>
        {
            using var tray = new TrayIconService(new LoggingService());
            tray.SetStatus(new TrayStatus(true, 4, 1));

            var menu = tray.BuildMenu();

            // Separators are Separator elements; the order of the rest is the order the user reads.
            var layout = menu.Items.Cast<object>()
                .Select(item => item is Separator ? "|" : (string)((MenuItem)item).Header)
                .ToList();
            Assert.Equal(
                [
                    tray.SummaryText, "|",
                    Text("TrayOpen"), Text("TrayScan"), "|",
                    Text("ToolbarCleanupLabel"), Text("ToolbarUninstallerLabel"), Text("HistoryButton"),
                    Text("SettingsButton"), Text("HelpTitle"), "|",
                    Text("TrayExit"),
                ],
                layout);

            // No install action in the tray (decision of the owner): a tray click never installs anything.
            var texts = layout.Where(text => text != "|").ToList();
            Assert.DoesNotContain(Text("InstallSelectedButton"), texts);
            Assert.DoesNotContain(texts, text => text.Contains("update all", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(texts, text => text.Contains("alle aktualisieren", StringComparison.OrdinalIgnoreCase));

            var summary = (MenuItem)menu.Items[0];
            Assert.False(summary.IsEnabled);
            Assert.Equal(string.Format(Text("TrayCountCritical"), 4, 1), summary.Header);
        });
    }

    [Fact]
    public void Each_window_entry_raises_its_own_request()
    {
        WpfHarness.OnUiThread(() =>
        {
            using var tray = new TrayIconService(new LoggingService());
            var raised = new List<string>();
            tray.OpenRequested += () => raised.Add("open");
            tray.ScanRequested += () => raised.Add("scan");
            tray.CleanupRequested += () => raised.Add("cleanup");
            tray.UninstallerRequested += () => raised.Add("uninstaller");
            tray.HistoryRequested += () => raised.Add("history");
            tray.SettingsRequested += () => raised.Add("settings");
            tray.HelpRequested += () => raised.Add("help");
            tray.ExitRequested += () => raised.Add("exit");

            var menu = tray.BuildMenu();
            foreach (var item in menu.Items.OfType<MenuItem>().Where(item => item.IsEnabled))
                item.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));

            Assert.Equal(["open", "scan", "cleanup", "uninstaller", "history", "settings", "help", "exit"], raised);
        });
    }
}
