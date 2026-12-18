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

    /// <summary>
    /// Each browser is a tile whose header (checkbox, brand mark, name, size) and expanded sub-rows stay inside the window at the
    /// minimum width in both languages: nothing clipped, every right edge inside the content margin, and the sub-rows sit
    /// further right than the tile header.
    /// </summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Cleanup_browser_tile_and_its_sub_rows_fit_at_the_minimum_width(string language)
    {
        RenderResult? result = null;
        WpfHarness.OnUiThread(() =>
        {
            var root = TestTempRun.Create("wu-test-browser-tiles-");
            var edge = Path.Combine(root, "Edge", "Default");
            Placeholder(Path.Combine(edge, "Cache", "Cache_Data", "data_1"), 412_000_000);
            Placeholder(Path.Combine(edge, "Code Cache", "js", "index"), 38_000_000);
            Placeholder(Path.Combine(edge, "Network", "Cookies"), 2_100_000);
            Placeholder(Path.Combine(edge, "Sessions", "Session_1"), 6_400_000);

            CleanupCatalog.BrowsersForTest.Value =
            [
                new InstalledBrowser("edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"], [new BrowserProfile("Default", edge, edge)]),
                new InstalledBrowser("firefox", "Firefox", BrowserFamily.Firefox, ["firefox"], [new BrowserProfile("default-release", Path.Combine(root, "Firefox"), null)]),
            ];

            try
            {
                LocalizationService.Instance.Apply(language);

                var logging = new LoggingService();
                var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
                var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
                WpfHarness.WaitForCleanupCatalog(viewModel);
                WpfHarness.WaitPumping(viewModel.StartScanOfAsync(viewModel.Items.Where(i => i.Target.Browser is not null).ToList()));

                foreach (var item in viewModel.Items)
                    item.IsSelected = false;

                var group = viewModel.Groups.Single(g => g.Key == CleanupGroupKey.Browser);
                Assert.True(group.HasBrowserTiles);
                var tile = group.BrowserTiles.Single(t => t.Id == "edge");
                viewModel.Items.Single(i => i.Target.Id == "browser:edge:cookies").IsSelected = true;
                tile.IsExpanded = true;

                var window = new CleanupWindow(viewModel) { DisplayPercent = 42 };
                var content = (FrameworkElement)window.Content;
                result = WpfHarness.RenderWindow(window, $"cleanup-browser-tile-{language}", (int)window.MinWidth, 2600);
                content.UpdateLayout();
                Thread.Sleep(300);
                content.UpdateLayout();

                T OfTile<T>(string name) where T : FrameworkElement =>
                    FindAllByName<T>(content, name).First(e => ReferenceEquals(e.DataContext, tile) && IsShown(e));

                var tileName = OfTile<TextBlock>("TileName");
                var tileSize = OfTile<TextBlock>("TileSizeText");
                Assert.Equal("Microsoft Edge", tileName.Text);
                Assert.True(tileName.DesiredSize.Width <= tileName.ActualWidth + 1, "the tile name is clipped");
                Assert.True(tileSize.DesiredSize.Width <= tileSize.ActualWidth + 1, "the tile size is clipped");
                Assert.True(RightEdge(tileSize, content) <= content.ActualWidth - 24, "the tile size ends past the window's content edge");

                var rows = FindAllByName<TextBlock>(content, "ItemTitle")
                    .Where(t => t.DataContext is CleanupItemViewModel { Target.Browser.Browser.Id: "edge" } && IsShown(t))
                    .ToList();
                Assert.True(rows.Count >= 4, $"only {rows.Count} sub-rows of the expanded tile are shown");
                Assert.Contains(rows, r => r.Text == LocalizationService.Instance["CleanupBrowserRowCookies"]);

                var nameLeft = tileName.TransformToAncestor(content).Transform(new Point(0, 0)).X;
                foreach (var row in rows)
                {
                    Assert.True(row.DesiredSize.Width <= row.ActualWidth + 1, $"the sub-row title '{row.Text}' is clipped");
                    Assert.True(row.TransformToAncestor(content).Transform(new Point(0, 0)).X > nameLeft - 40,
                        $"the sub-row '{row.Text}' is not indented under its tile");
                }

                foreach (var size in FindAllByName<TextBlock>(content, "ItemSizeText")
                             .Where(t => t.DataContext is CleanupItemViewModel { Target.Browser.Browser.Id: "edge" } && IsShown(t)))
                    Assert.True(RightEdge(size, content) <= content.ActualWidth - 24, $"the sub-row size '{size.Text}' ends past the content edge");

                var other = group.BrowserTiles.Single(t => t.Id == "firefox");
                Assert.False(other.IsExpanded);
            }
            finally
            {
                CleanupCatalog.BrowsersForTest.Value = null;
            }
        });

        AssertRendered(result);
    }

    private static double RightEdge(FrameworkElement element, FrameworkElement root) =>
        element.TransformToAncestor(root).Transform(new Point(element.ActualWidth, 0)).X;

    private static void Placeholder(string path, long bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        stream.SetLength(bytes);
    }
}
