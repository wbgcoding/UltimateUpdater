using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The error window of a failure with an unknown code: the "Search the web" button sits beside the lookup button, fully visible in the longest copy.</summary>
    [Fact]
    public void Error_detail_window_shows_the_search_web_button_for_an_unknown_code()
    {
        RenderResult? result = null;
        double buttonRight = 0, windowWidth = 0;

        WpfHarness.OnUiThread(() =>
        {
            // The harness view model puts the app into the language; the dialog reads it from there.
            _ = CreateMainViewModel("de");

            var viewModel = new ErrorDetailViewModel(
                "Firefox", "winget", "128.0.3 → 129.0.1", "Installer failed with error 0x80070005.", new LoggingService());
            var window = new ErrorDetailWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            windowWidth = window.Width;
            result = WpfHarness.RenderWindow(window, "error-detail-search-web-de", (int)window.Width, 420);

            var button = FindByName<Button>(content, "SearchWebButton");
            Assert.NotNull(button);
            Assert.Equal(Visibility.Visible, button!.Visibility);
            Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0);
            buttonRight = button.TransformToAncestor(content).Transform(new Point(0, 0)).X + button.ActualWidth;
        });

        AssertRendered(result);
        Assert.True(buttonRight <= windowWidth, $"The button ends at {buttonRight:0}px, past the {windowWidth:0}px window.");
    }
}
