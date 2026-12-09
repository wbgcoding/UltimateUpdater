using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The browser section's header says, beside a caution dot, that ticked cookies or sessions log the user out of
    /// websites. It is absent while only harmless rows are ticked, and in both languages it stays inside the window
    /// at the minimum width.
    /// </summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Cleanup_browser_group_shows_the_login_warning_when_cookies_are_ticked(string language)
    {
        RenderResult? result = null;
        WpfHarness.OnUiThread(() =>
        {
            // Set on the UI thread itself: the catalogue is built from there.
            CleanupCatalog.BrowsersForTest.Value =
            [
                new InstalledBrowser("edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"],
                    [new BrowserProfile("Default", @"C:\fake\Default", @"C:\fake\Default")]),
            ];

            try
            {
                LocalizationService.Instance.Apply(language);

                var logging = new LoggingService();
                var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
                var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
                WpfHarness.WaitForCleanupCatalog(viewModel);

                foreach (var item in viewModel.Items)
                {
                    item.IsScanning = false;
                    item.IsSelected = false;
                }

                var cache = viewModel.Items.Single(i => i.Target.Id == "browser:edge:cache");
                var cookies = viewModel.Items.Single(i => i.Target.Id == "browser:edge:cookies");
                cache.IsSelected = true;

                var window = new CleanupWindow(viewModel) { DisplayPercent = 42 };
                var content = (FrameworkElement)window.Content;
                result = WpfHarness.RenderWindow(window, $"cleanup-browser-warning-{language}", (int)window.MinWidth, 2400);

                List<TextBlock> Shown() => FindAllByName<TextBlock>(content, "BrowserWarningText")
                    .Where(t => t.ActualWidth > 0 && IsShown(t))
                    .ToList();

                Assert.Empty(Shown());

                cookies.IsSelected = true;
                content.UpdateLayout();
                Thread.Sleep(300);
                content.UpdateLayout();

                var line = Assert.Single(Shown());
                Assert.Equal(LocalizationService.Instance["CleanupBrowserGroupWarning"], line.Text);
                var right = line.TransformToAncestor(content).Transform(new Point(line.ActualWidth, 0)).X;
                Assert.True(right <= content.ActualWidth - 24, $"the warning ends at {right:F1}, past the window's content edge {content.ActualWidth:F1}");
                Assert.True(line.DesiredSize.Width <= line.ActualWidth + 1, "the browser warning is clipped");

                cookies.IsSelected = false;
                content.UpdateLayout();
                Assert.Empty(Shown());
            }
            finally
            {
                CleanupCatalog.BrowsersForTest.Value = null;
            }
        });

        AssertRendered(result);
    }
}
