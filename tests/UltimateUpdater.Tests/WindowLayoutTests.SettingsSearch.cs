using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The search box sits above the section list (wide) or in a row of its own over the page (narrow), and the
    /// result list that opens under it wraps long titles inside its fixed width instead of clipping them, in both
    /// languages and both sizes. The popup itself is a window of its own that an unshown test window cannot host,
    /// so its content is laid out on its own.
    /// </summary>
    [Theory]
    [InlineData("en", 800, "restore")]
    [InlineData("en", 604, "restore")]
    [InlineData("de", 800, "wiederherst")]
    [InlineData("de", 604, "wiederherst")]
    public void Settings_search_popup_does_not_clip(string language, int width, string query)
    {
        WpfHarness.OnUiThread(() =>
        {
            SettingsWindow window;
            if (language == "de")
            {
                (window, _) = SettingsWindowForCards();
                AssertRendered(WpfHarness.RenderWindow(window, $"settings-search-de-{width}", width, 720));
            }
            else
            {
                (window, _, _) = LayOutSettingsWindow(width);
            }

            window.RebuildSearch();
            var root = (FrameworkElement)window.FindName("SettingsRoot")!;
            var host = (FrameworkElement)window.FindName("SettingsSearchHost")!;
            var box = (FrameworkElement)window.FindName("SettingsSearchBox")!;
            var scroll = (FrameworkElement)window.FindName("SettingsScroll")!;

            // the box is laid out, inside the window, and nothing sits on top of it
            Assert.True(box.ActualWidth > 100 && box.ActualHeight > 10, $"the search box was not laid out ({box.ActualWidth:0}x{box.ActualHeight:0})");
            var boxRect = new Rect(box.TransformToAncestor(root).Transform(new Point(0, 0)), new Size(box.ActualWidth, box.ActualHeight));
            Assert.True(boxRect.Left >= 0 && boxRect.Right <= root.ActualWidth + 0.5, $"the box sticks out of the window ({boxRect})");
            var scrollTop = scroll.TransformToAncestor(root).Transform(new Point(0, 0)).Y;
            var scrollLeft = scroll.TransformToAncestor(root).Transform(new Point(0, 0)).X;
            if (width >= SettingsWindow.NavigationMinWidth)
            {
                Assert.True(boxRect.Right <= scrollLeft + 0.5, "the box runs into the page");
                var nav = (FrameworkElement)window.FindName("SettingsNav")!;
                Assert.True(nav.TransformToAncestor(root).Transform(new Point(0, 0)).Y >= boxRect.Bottom - 0.5, "the section list starts above the box's bottom");
            }
            else
            {
                Assert.True(scrollTop >= boxRect.Bottom - 0.5, $"the page starts at {scrollTop:0}, over the box that ends at {boxRect.Bottom:0}");
                Assert.True(host.ActualWidth > 300, $"the narrow search row is only {host.ActualWidth:0} px wide");
            }

            // the result list: a hit exists, and every line fits the popup's width
            var matches = SettingsSearchIndex.Search(window.SearchEntries, query);
            Assert.NotEmpty(matches);
            var popup = (System.Windows.Controls.Primitives.Popup)window.FindName("SettingsSearchPopup")!;
            var results = (ListBox)window.FindName("SettingsSearchResults")!;
            var empty = (TextBlock)window.FindName("SettingsSearchEmpty")!;
            results.ItemsSource = matches;
            empty.Text = string.Format(LocalizationService.Instance["SettingsSearchNoResults"], new string('x', 60));

            var surface = (FrameworkElement)popup.Child;
            surface.DataContext = window.DataContext;
            surface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            surface.Arrange(new Rect(surface.DesiredSize));
            surface.UpdateLayout();

            Assert.Equal(300, surface.ActualWidth, 0.5);
            foreach (var block in FindAllDescendants<TextBlock>(surface))
            {
                var relative = block.TransformToAncestor(surface).Transform(new Point(0, 0)).X + block.ActualWidth;
                Assert.True(relative <= surface.ActualWidth + 0.5, $"'{block.Text}' is clipped by the popup ({relative:0} > {surface.ActualWidth:0})");
                Assert.True(block.ActualHeight > 0, $"'{block.Text}' has no height");
            }
        });
    }
}
