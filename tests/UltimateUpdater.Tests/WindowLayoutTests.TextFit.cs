using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Views.Main;
using UltimateUpdater.Views.Uninstall;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The width the text would need on one line; a TextBlock narrower than that shows an ellipsis or a cut.</summary>
    private static double NaturalTextWidth(TextBlock block) =>
        new FormattedText(
            block.Text, CultureInfo.CurrentCulture, block.FlowDirection,
            new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
            block.FontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;

    private static bool IsTextTrimmed(TextBlock block) =>
        block.TextTrimming != TextTrimming.None && block.ActualWidth + 0.5 < NaturalTextWidth(block);

    /// <summary>
    /// At the minimum window width, in German (the longest selection summary), the footer must not squeeze the
    /// source pills into a sliver: the summary and buttons wrap, the pills keep the room they need and none of
    /// their text ends in an ellipsis.
    /// </summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Main_window_pill_texts_are_not_trimmed_at_the_minimum_size(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            viewModel.ProviderStatuses.Clear();
            AddStatus(viewModel, "scoop", ProviderScanState.Error, 0, "mock failure");
            AddStatus(viewModel, "winget", ProviderScanState.Done, 4);
            AddStatus(viewModel, "windowsupdate", ProviderScanState.Done, 2, category: UpdateCategory.SystemAndDrivers);
            AddStatus(viewModel, "pip", ProviderScanState.Done, 2, category: UpdateCategory.DeveloperTools);
            AddStatus(viewModel, "npm", ProviderScanState.Done, 0, category: UpdateCategory.DeveloperTools);
            viewModel.SelectAllCommand.Execute(null);

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"main-pill-text-min-{language}", (int)window.MinWidth, (int)window.MinHeight);

            var pills = FindAllByName<Border>(content, "PillBorder").Concat(FindAllByName<Border>(content, "PillsSummaryBorder"))
                .Where(pill => pill.Visibility == Visibility.Visible && pill.ActualWidth > 0)
                .ToList();
            Assert.NotEmpty(pills);

            foreach (var pill in pills)
                foreach (var block in FindAllDescendants<TextBlock>(pill).Where(block => block.ActualWidth > 0))
                    Assert.False(IsTextTrimmed(block),
                        $"pill '{System.Windows.Automation.AutomationProperties.GetName(pill)}': '{block.Text}' is {block.ActualWidth:0} px wide and needs {NaturalTextWidth(block):0}");

            // The buttons stay inside the window as well: wrapping must not push them out.
            var actionButtons = FindByName<FrameworkElement>(content, "ActionButtons");
            Assert.NotNull(actionButtons);
            var right = actionButtons!.TransformToAncestor(content).Transform(new Point(0, 0)).X + actionButtons.ActualWidth;
            Assert.True(right <= content.ActualWidth + 0.5, "the footer buttons leave the window");
        });
    }

    /// <summary>The uninstaller's search placeholder is the longest German hint in the toolbar: at the minimum width it must show whole.</summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("pl")]
    [InlineData("ro")]
    [InlineData("tr")]
    public void Uninstaller_search_placeholder_is_not_cut_at_the_minimum_size(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("light");

            var window = new UninstallerWindow(CreateUninstallerViewModel());
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"uninstaller-placeholder-min-{language}", (int)window.MinWidth, (int)window.MinHeight);

            var search = FindByName<FrameworkElement>(content, "SearchBox")!;
            var placeholder = LocalizationService.Instance["UninstallerSearchPlaceholder"];
            var block = FindAllDescendants<TextBlock>(search).FirstOrDefault(candidate => candidate.Text == placeholder);
            Assert.NotNull(block);

            // The placeholder is clipped by the box rather than trimmed: its right edge must lie inside the box.
            var boxRight = search.TransformToAncestor(content).Transform(new Point(0, 0)).X + search.ActualWidth;
            var textRight = block!.TransformToAncestor(content).Transform(new Point(0, 0)).X + NaturalTextWidth(block);
            Assert.True(textRight <= boxRight - 6, $"the placeholder '{placeholder}' needs {textRight:0} but the box ends at {boxRight:0}");
        });
    }
}
