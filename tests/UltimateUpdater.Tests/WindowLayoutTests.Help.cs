using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Help;
using UltimateUpdater.ViewModels.Popups;
using UltimateUpdater.Views.Behaviors;
using Xunit;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The help in both of its languages: every paragraph, tip and shortcut line is on the page, nothing clipped to nothing, and the German page really is German.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Help_window_shows_every_section_in_english_and_german(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("light");

            var viewModel = new HelpViewModel(HelpTopic.Uninstaller, new LoggingService());
            foreach (var section in viewModel.ShortcutSections)
                section.IsExpanded = true;

            var window = new HelpWindow(viewModel);
            var content = (DependencyObject)window.Content;
            result = WpfHarness.RenderWindow(window, $"help-{language}", 560, 1900);

            var texts = FindAllDescendants<TextBlock>(content)
                .Select(block => block.Text)
                .ToHashSet();

            var expected = new List<string>
            {
                viewModel.StartTitle, viewModel.StartBody, viewModel.TableTitle, viewModel.TableBody,
                viewModel.SourcesTitle, viewModel.SourcesBody, viewModel.TipsTitle, viewModel.KeysTitle,
                viewModel.ProblemTitle, viewModel.ProblemBody,
            };
            expected.AddRange(viewModel.Tips);
            foreach (var section in viewModel.ShortcutSections)
            {
                expected.Add(section.Title);
                foreach (var line in section.Lines)
                {
                    expected.Add(line.Keys);
                    expected.Add(line.Description);
                }
            }

            Assert.True(viewModel.Tips.Count >= 4, "The help lists at least four tips.");
            var missing = expected.Where(text => !texts.Contains(text)).ToList();
            Assert.True(missing.Count == 0, $"Not on the page: {string.Join(" | ", missing)}");

            Assert.StartsWith(language == "de" ? "Drücke auf" : "Press Check", viewModel.StartBody);
            Assert.Equal(HelpTopic.Uninstaller, viewModel.ShortcutSections[0].Topic);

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

    /// <summary>The key caps keep their full text and the description beside them keeps real room, at the window's smallest width in German (the longest descriptions).</summary>
    [Fact]
    public void Help_window_keys_column_does_not_clip()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");
            ApplyTheme("light");

            var viewModel = new HelpViewModel(HelpTopic.Main, new LoggingService());
            foreach (var section in viewModel.ShortcutSections)
                section.IsExpanded = true;

            var window = new HelpWindow(viewModel);
            var width = (int)window.MinWidth;
            var content = (DependencyObject)window.Content;
            WpfHarness.RenderWindow(window, "help-keys-de-narrow", width, 1900);

            var keys = viewModel.ShortcutSections.SelectMany(section => section.Lines).Select(line => line.Keys).ToHashSet();
            var caps = FindAllDescendants<Border>(content)
                .Where(border => border.Child is TextBlock block && keys.Contains(block.Text))
                .ToList();

            Assert.Equal(viewModel.ShortcutSections.Sum(section => section.Lines.Count), caps.Count);

            foreach (var cap in caps)
            {
                var block = (TextBlock)cap.Child;
                Assert.True(cap.ActualWidth + 0.5 >= block.ActualWidth + cap.Padding.Left + cap.Padding.Right,
                    $"The key cap for '{block.Text}' is {cap.ActualWidth}px, narrower than its text.");

                var grid = (Grid)cap.Parent;
                var description = grid.Children.OfType<TextBlock>().Single();
                Assert.True(description.ActualWidth >= 120, $"The description beside '{block.Text}' got only {description.ActualWidth}px.");
                Assert.True(grid.ActualWidth <= width, $"The line for '{block.Text}' is wider than the window.");
            }

            viewModel.Dispose();
            window.Close();

            ApplyTheme("dark");
        });
    }
}
