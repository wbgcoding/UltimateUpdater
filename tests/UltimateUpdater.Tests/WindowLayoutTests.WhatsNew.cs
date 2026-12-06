using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("fr")]
    public void Whats_new_window_fits(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            // The main view model applies the language the window texts read.
            CreateMainViewModel(language);
            var viewModel = new WhatsNewViewModel(new Version(1, 1, 2), new Version(1, 2, 0), new LoggingService());
            var window = new WhatsNewWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"whats-new-{language}", 460, 400);

            var headline = FindByName<TextBlock>(content, "WhatsNewHeadline");
            var body = FindByName<TextBlock>(content, "WhatsNewBodyText");
            var buttons = FindByName<StackPanel>(content, "ButtonRow");
            Assert.NotNull(headline);
            Assert.NotNull(body);
            Assert.NotNull(buttons);
            foreach (var text in new[] { headline!, body! })
            {
                Assert.True(text.ActualWidth > 0 && text.ActualHeight > 0, $"Not laid out: {language}");
                text.Measure(new Size(text.ActualWidth + text.Margin.Left + text.Margin.Right, double.PositiveInfinity));
                Assert.True(text.DesiredSize.Height - text.Margin.Top - text.Margin.Bottom <= text.ActualHeight + 1, $"Clipped: {language} {text.Name}");
            }

            Assert.True(buttons!.ActualWidth <= content.RenderSize.Width, $"Buttons wider than the window: {language}");
            Assert.Contains("1.2.0", headline!.Text);
        });
    }
}
