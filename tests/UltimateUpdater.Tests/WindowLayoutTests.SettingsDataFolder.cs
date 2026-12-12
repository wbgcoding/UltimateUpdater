using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The data folder path under its title is a read-only text box. Its text area must be taller than one
    /// line: a box whose text area is exactly one line high clips the descenders of the path at some display
    /// scales, and the template's own outline sits right under the glyphs.</summary>
    [Theory]
    [InlineData("en", 800)]
    [InlineData("de", 520)]
    public void Settings_data_folder_path_has_room_for_a_full_line(string language, double width)
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            LocalizationService.Instance.Apply(language);
            var viewModel = new SettingsViewModel(
                settings, logging, new ThemeService(), new AutostartService(logging), ["winget"]);
            var (window, _, _) = LayOutSettingsWindow(viewModel, width);

            var box = (TextBox)window.FindName("DataFolderPathText")!;
            Assert.True(box.ActualHeight > 0, "the data folder path was never laid out");

            var line = box.FontSize * box.FontFamily.LineSpacing;
            var host = VisualDescendants<ScrollViewer>(box).First();
            Assert.True(host.ActualHeight >= line + 1.5,
                $"the path's text area is {host.ActualHeight} high, one line needs {line} plus some room below the glyphs");

            window.Close();
            LocalizationService.Instance.Apply("de");
        });
    }
}
