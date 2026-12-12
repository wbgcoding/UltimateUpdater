using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The status strip names when the last complete scan ended, in the UI language, under the table's headline area; a cached-result banner takes the place of the line.</summary>
    [Fact]
    public void Scan_status_strip_shows_the_last_checked_line_in_german()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel("de");
            Populate(viewModel);
            settings.Current.Ui.LastScanCompleted = DateTimeOffset.UtcNow;

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, "scan-status-last-checked-de", 1100, 700);

            var line = FindByName<TextBlock>(content, "LastCheckedLine")!;
            Assert.Equal(Visibility.Visible, line.Visibility);
            Assert.StartsWith("Zuletzt gesucht: heute um ", line.Text);
            Assert.True(line.ActualWidth > 0 && line.ActualHeight > 0);

            // The cached-result banner already speaks for the table: the line steps aside.
            viewModel.CachedResultSavedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
            window.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, line.Visibility);
        });

        AssertRendered(result);
    }
}
