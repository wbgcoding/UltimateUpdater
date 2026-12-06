using System.Windows.Controls;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>A section of the settings page lives in a control with its own name scope; the window still
/// has to find an element of it by name (navigation tags, tests, the review harness).</summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class SettingsFindNameBridgeTests
{
    private static SettingsWindow CreateWindow()
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging);
        LocalizationService.Instance.Apply("en");
        var sourceIds = SourceRegistry.CreateAll(logging).Select(s => s.Id).ToList();
        var viewModel = new SettingsViewModel(
            settings, logging, new ThemeService(), new AutostartService(logging), sourceIds);
        var window = new SettingsWindow(viewModel);
        _ = WpfHarness.RenderWindow(window, "settings-findname-bridge", (int)window.Width, (int)window.Height);
        return window;
    }

    [Fact]
    public void The_window_finds_a_section_header_by_name_and_returns_null_for_an_unknown_name()
    {
        WpfHarness.OnUiThread(() =>
        {
            var window = CreateWindow();

            Assert.IsType<TextBlock>(window.FindName("ScanHeader"));
            Assert.Null(window.FindName("NoSuchName"));
            window.Close();
        });
    }

    [Fact]
    public void Every_navigation_entry_tag_resolves_to_an_element_of_the_page()
    {
        WpfHarness.OnUiThread(() =>
        {
            var window = CreateWindow();
            var nav = (ListBox)window.FindName("SettingsNav")!;

            foreach (var entry in nav.Items.OfType<ListBoxItem>())
                Assert.NotNull(window.FindName((string)entry.Tag));

            window.Close();
        });
    }
}
