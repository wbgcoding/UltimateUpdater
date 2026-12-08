using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.ViewModels.Automation;
using UltimateUpdater.Views.Automation;
using Xunit;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    private const int PromptWidth = 380;
    private const int PromptMaxHeight = 520;

    private static IReadOnlyList<PromptLine> PromptLines(int count) =>
        [.. Enumerable.Range(1, count).Select(i => new PromptLine(
            i == 2 ? "Microsoft.VisualStudio.2022.BuildTools.Preview.WithAllWorkloadsAndComponents" : $"Program number {i}",
            $"{i}.0.1 to {i}.1.0",
            i == 3))];

    /// <summary>Renders one prompt at its fixed 380 px width in the given language and theme and returns the pieces the checks read.</summary>
    private static RenderResult? RenderPrompt(string language, string theme, AutomationPromptViewModel viewModel, string name, Action<FrameworkElement> check)
    {
        RenderResult? result = null;
        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme(theme);
            var window = new AutomationPromptWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"{name}-{language}-{theme}", PromptWidth, PromptMaxHeight);
            check(content);
            viewModel.Dispose();
        });

        WpfHarness.OnUiThread(() => ApplyTheme("dark"));
        return result;
    }

    /// <summary>The three buttons share one row inside the window in every language, none of their labels is cut, and the text and the list stay in their own bands.</summary>
    [Theory]
    [InlineData("en", "light")]
    [InlineData("en", "dark")]
    [InlineData("de", "light")]
    [InlineData("de", "dark")]
    [InlineData("ja", "light")]
    public void Automation_prompt_keeps_its_buttons_on_one_row(string language, string theme)
    {
        var viewModel = AutomationPromptViewModel.ForUpdates(PromptLines(4), culture: new CultureInfo(language));

        var result = RenderPrompt(language, theme, viewModel, "prompt-updates", content =>
        {
            var buttons = new[] { "PrimaryButton", "LaterButton", "OpenAppButton" }
                .Select(name => FindByName<Wpf.Ui.Controls.Button>(content, name)!)
                .ToList();

            Assert.All(buttons, button =>
            {
                Assert.True(button.ActualWidth > 40, $"{button.Name} is only {button.ActualWidth:0}px wide.");
                var label = FindFirstDescendant<TextBlock>(button)!;
                Assert.True(label.ActualHeight + 8 <= button.ActualHeight + 0.5, $"{button.Name}: the label ({label.ActualHeight:0}px) does not fit the button ({button.ActualHeight:0}px).");
                var origin = button.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + button.ActualWidth <= PromptWidth, $"{button.Name} sits outside the {PromptWidth}px window.");
            });

            var tops = buttons.Select(b => b.TransformToAncestor(content).Transform(new Point(0, 0)).Y).ToList();
            Assert.True(tops.Max() - tops.Min() < 1, $"The buttons are not on one row: {string.Join(", ", tops.Select(t => t.ToString("0")))}.");

            var text = FindByName<TextBlock>(content, "PromptText")!;
            var lines = FindByName<ScrollViewer>(content, "PromptLinesScroll")!;
            var textBottom = text.TransformToAncestor(content).Transform(new Point(0, text.ActualHeight)).Y;
            var linesTop = lines.TransformToAncestor(content).Transform(new Point(0, 0)).Y;
            Assert.True(textBottom <= linesTop + 0.5, $"The text ends at {textBottom:0}px, over the list at {linesTop:0}px.");
            Assert.True(text.ActualWidth <= PromptWidth - 40 + 0.5, "The text is wider than its band.");

            var linesBottom = lines.TransformToAncestor(content).Transform(new Point(0, lines.ActualHeight)).Y;
            Assert.True(linesBottom <= tops.Min() + 0.5, "The list reaches into the buttons.");
            Assert.True(lines.ScrollableHeight <= 0.5, "Four lines should not need a scroll bar.");

            var footer = FindByName<TextBlock>(content, "PromptAutoCloseText")!;
            Assert.True(footer.ActualHeight > 0 && footer.ActualWidth <= PromptWidth - 40 + 0.5, "The auto close note is missing or too wide.");
        });

        AssertRendered(result);
    }

    /// <summary>Twelve lines scroll inside the list: the window stays within its maximum height and the buttons stay in view.</summary>
    [Theory]
    [InlineData("en", "light")]
    [InlineData("de", "dark")]
    public void Automation_prompt_scrolls_a_long_list_and_keeps_the_buttons_in_view(string language, string theme)
    {
        var viewModel = AutomationPromptViewModel.ForUpdates(PromptLines(12), culture: new CultureInfo(language));

        var result = RenderPrompt(language, theme, viewModel, "prompt-long", content =>
        {
            var lines = FindByName<ScrollViewer>(content, "PromptLinesScroll")!;
            Assert.True(lines.ScrollableHeight > 0, "Twelve lines did not scroll.");
            Assert.True(lines.ActualHeight <= 216 + 0.5, $"The list is {lines.ActualHeight:0}px high, more than eight lines.");

            var primary = FindByName<Wpf.Ui.Controls.Button>(content, "PrimaryButton")!;
            var buttonBottom = primary.TransformToAncestor(content).Transform(new Point(0, primary.ActualHeight)).Y;
            Assert.True(buttonBottom <= PromptMaxHeight, $"The buttons end at {buttonBottom:0}px, past the {PromptMaxHeight}px maximum.");

            var shields = FindAllDescendants<Wpf.Ui.Controls.SymbolIcon>(lines).Count(icon => icon.Visibility == Visibility.Visible);
            Assert.Equal(1, shields);
        });

        AssertRendered(result);
    }

    /// <summary>The cleanup prompt carries its profile and size sentence and has no admin lines marked.</summary>
    [Fact]
    public void Automation_prompt_for_a_cleanup_shows_the_profile_sentence()
    {
        var viewModel = AutomationPromptViewModel.ForCleanup(
            "Weekly", "5.4 GB", [new PromptLine("Temporary files", "1.2 GB", false)], culture: new CultureInfo("en"));

        var result = RenderPrompt("en", "light", viewModel, "prompt-cleanup", content =>
        {
            var text = FindByName<TextBlock>(content, "PromptText")!;
            Assert.Equal("Profile Weekly would free about 5.4 GB.", text.Text);
        });

        AssertRendered(result);
    }

    /// <summary>The admin prompt has two buttons that fill the row, no "Open app", every line carries its admin note and nothing is clipped at 380 px.</summary>
    [Theory]
    [InlineData("en", "light")]
    [InlineData("en", "dark")]
    [InlineData("de", "light")]
    [InlineData("de", "dark")]
    public void Automation_prompt_for_skipped_admin_steps_has_two_buttons_and_fits(string language, string theme)
    {
        AdminSkippedEntry[] entries =
        [
            new("7-Zip", "23.01 to 24.05", "updates"),
            new("Microsoft.VisualStudio.2022.BuildTools.Preview.WithAllWorkloadsAndComponents", "17.9 to 17.10", "updates"),
            new("Windows Update leftovers", "3.4 GB", "cleanup"),
        ];
        var viewModel = AutomationPromptViewModel.ForAdminSkipped(
            entries, new Dictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>>(), culture: new CultureInfo(language));

        var result = RenderPrompt(language, theme, viewModel, "prompt-admin-skipped", content =>
        {
            var primary = FindByName<Wpf.Ui.Controls.Button>(content, "PrimaryButton")!;
            var later = FindByName<Wpf.Ui.Controls.Button>(content, "LaterButton")!;
            var openApp = FindByName<Wpf.Ui.Controls.Button>(content, "OpenAppButton")!;

            Assert.Equal(Visibility.Collapsed, openApp.Visibility);
            Assert.True(primary.ActualWidth > 80 && later.ActualWidth > 40, "A button collapsed.");
            var primaryRight = primary.TransformToAncestor(content).Transform(new Point(primary.ActualWidth, 0)).X;
            var laterRight = later.TransformToAncestor(content).Transform(new Point(later.ActualWidth, 0)).X;
            Assert.True(laterRight <= PromptWidth - 20 + 0.5 && laterRight > PromptWidth - 40, $"The buttons stop at {laterRight:0}px, not at the right edge of the band.");
            Assert.True(primaryRight < later.TransformToAncestor(content).Transform(new Point(0, 0)).X, "The buttons overlap.");

            foreach (var button in new[] { primary, later })
            {
                var label = FindFirstDescendant<TextBlock>(button)!;
                Assert.True(label.ActualHeight + 8 <= button.ActualHeight + 0.5, $"{button.Name}: the label does not fit the button.");
            }

            var text = FindByName<TextBlock>(content, "PromptText")!;
            var lines = FindByName<ScrollViewer>(content, "PromptLinesScroll")!;
            Assert.True(text.TransformToAncestor(content).Transform(new Point(0, text.ActualHeight)).Y <= lines.TransformToAncestor(content).Transform(new Point(0, 0)).Y + 0.5, "The text runs into the list.");
            Assert.Equal(3, FindAllDescendants<Wpf.Ui.Controls.SymbolIcon>(lines).Count(icon => icon.Visibility == Visibility.Visible));
        });

        AssertRendered(result);
    }
}
