using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The About card carries the "Changelog" button above the problem report button, same width, inside the window.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("fr")]
    public void About_card_offers_the_changelog_button(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (mainViewModel, _, _) = CreateMainViewModel(language);
            // Laid out in a host of its own (see LayOutSettingsWindow): an unshown window can measure its
            // content at no size under load, leaving the buttons without a width.
            var (window, _, _) = LayOutSettingsWindow(
                mainViewModel.CreateSettingsViewModel(), 800,
                w => ((Expander)w.FindName("AboutExpander")!).IsExpanded = true);

            var root = VisualRoot((FrameworkElement)window.FindName("AboutExpander")!);

            var changelog = window.FindName("AboutChangelogButton") as Wpf.Ui.Controls.Button;
            var report = window.FindName("AboutReportProblemButton") as Wpf.Ui.Controls.Button;
            Assert.NotNull(changelog);
            Assert.NotNull(report);
            Assert.True(changelog!.ActualWidth > 0 && changelog.ActualHeight > 0, "the changelog button was never laid out");
            Assert.Equal(LocalizationService.Instance["ChangelogTitle"], changelog.Content);
            Assert.True(changelog.Command.CanExecute(null));

            var changelogBounds = changelog.TransformToAncestor(root).TransformBounds(new Rect(0, 0, changelog.ActualWidth, changelog.ActualHeight));
            var reportBounds = report!.TransformToAncestor(root).TransformBounds(new Rect(0, 0, report.ActualWidth, report.ActualHeight));
            Assert.True(changelogBounds.Right <= root.ActualWidth + 0.5, $"the changelog button reaches past the window: {language}");
            Assert.True(changelogBounds.Bottom <= reportBounds.Top + 0.5, $"the buttons overlap: {language}");
        });
    }
}
