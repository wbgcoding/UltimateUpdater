using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.ViewModels.Popups;
using Xunit;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The diagnostics preview at its smallest width in every language that wraps differently: the four tab headers keep their text, the intro wraps above the tabs, the tab shows a text box with real room, and both buttons sit inside the window.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ja")]
    public void Diagnostics_preview_tabs_do_not_clip(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("light");

            var parts = new[]
            {
                new DiagnosticsPart(DiagnosticsBundle.SystemFileName, "App version: 1.0.0\r\nInstall kind: installed"),
                new DiagnosticsPart(DiagnosticsBundle.SourcesFileName, "winget: enabled, last scan ok, 3 rows"),
                new DiagnosticsPart(DiagnosticsBundle.SettingsFileName, "{\r\n  \"ui\": { \"theme\": \"system\" }\r\n}"),
                new DiagnosticsPart(DiagnosticsBundle.LogFileName,
                    string.Join("\r\n", Enumerable.Range(1, 80).Select(i => $"2026-12-06 10:00:{i % 60:00} I a long log line that must scroll inside the tab and never widen the window {i} {new string('x', 160)}"))),
            };

            var viewModel = new DiagnosticsPreviewViewModel(parts, new LoggingService());
            var window = new DiagnosticsPreviewWindow(viewModel);
            var width = (int)window.MinWidth;
            var height = (int)window.Height;
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"diagnostics-{language}", width, height);

            var tabs = FindByName<TabControl>(content, "DiagnosticsTabs")!;
            Assert.Equal(4, tabs.Items.Count);

            var headers = FindAllDescendants<TabItem>(tabs).ToList();
            Assert.Equal(4, headers.Count);
            Assert.All(headers, item => Assert.True(item.ActualWidth > 0 && item.ActualWidth <= width,
                $"A tab header is {item.ActualWidth:0}px wide in a {width}px window."));
            var lastHeaderRight = headers.Max(item => item.TransformToAncestor(content).Transform(new Point(item.ActualWidth, 0)).X);
            Assert.True(lastHeaderRight <= width, $"The tab headers end at {lastHeaderRight:0}px, past the {width}px window.");

            var intro = FindByName<FrameworkElement>(content, "DiagnosticsIntroText")!;
            var introBottom = intro.TransformToAncestor(content).Transform(new Point(0, intro.ActualHeight)).Y;
            var tabsTop = tabs.TransformToAncestor(content).Transform(new Point(0, 0)).Y;
            Assert.True(introBottom <= tabsTop + 1, $"The intro ends at {introBottom:0}px, over the tabs at {tabsTop:0}px.");

            var presenters = FindAllDescendants<ContentPresenter>(tabs).Select(p => $"{p.Name}:{p.Content?.GetType().Name}").ToList();
            var boxes = FindAllDescendants<TextBox>(tabs).ToList();
            Assert.True(boxes.Count == 1, $"selected={tabs.SelectedIndex} items={tabs.Items.Count} textboxes={boxes.Count} presenters=[{string.Join(", ", presenters)}]");
            var box = boxes[0];
            Assert.True(box.IsReadOnly);
            Assert.True(box.ActualWidth >= 300 && box.ActualHeight >= 150, $"The tab's text box is only {box.ActualWidth:0} x {box.ActualHeight:0}.");
            Assert.True(box.ActualWidth <= width, "A long log line widened the text box past the window.");

            foreach (var name in new[] { "DiagnosticsSaveButton", "DiagnosticsCancelButton" })
            {
                var button = FindByName<Button>(content, name)!;
                var origin = button.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + button.ActualWidth <= width, $"{name} sits outside the window ({origin.X:0} + {button.ActualWidth:0}).");
                Assert.True(origin.Y + button.ActualHeight <= height, $"{name} sits below the window.");
            }

            viewModel.Dispose();
            window.Close();
        });

        AssertRendered(result);

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");
            ApplyTheme("dark");
        });
    }
}
