using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.ViewModels.Settings;

namespace UltimateUpdater.Tests;

/// <summary>The section list beside the settings page follows the scroll position; a click that
/// scrolls nowhere must not leave it waiting for an arrival that never comes.</summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class SettingsNavigationTests
{
    private static SettingsWindow CreateWindow()
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging);
        LocalizationService.Instance.Apply("en");
        var sourceIds = SourceRegistry.CreateAll(logging).Select(s => s.Id).ToList();
        var viewModel = new SettingsViewModel(
            settings, logging, new ThemeService(), new AutostartService(logging), sourceIds);
        var window = new SettingsWindow(viewModel);
        _ = WpfHarness.RenderWindow(window, "settings-navigation", (int)window.Width, (int)window.Height);
        return window;
    }

    private static double TopOf(ScrollViewer scroll, FrameworkElement section) =>
        section.TransformToAncestor((UIElement)scroll.Content).Transform(new Point(0, 0)).Y;

    [Fact]
    public void Click_on_the_section_already_at_the_top_lets_a_later_scroll_move_the_highlight()
    {
        WpfHarness.OnUiThread(() =>
        {
            var window = CreateWindow();
            var scroll = (ScrollViewer)window.FindName("SettingsScroll")!;
            var nav = (ListBox)window.FindName("SettingsNav")!;
            var entries = nav.Items.OfType<ListBoxItem>().ToList();

            // the first click lands the page on the first section; the second one is already there,
            // scrolls nowhere and raises no scroll event
            window.ScrollToSection(entries[0]);
            scroll.UpdateLayout();
            var landed = scroll.VerticalOffset;
            window.ScrollToSection(entries[0]);
            scroll.UpdateLayout();
            Assert.Equal(landed, scroll.VerticalOffset);

            // a scrollbar drag afterwards must move the highlight
            var later = entries[4];
            scroll.ScrollToVerticalOffset(TopOf(scroll, (FrameworkElement)window.FindName((string)later.Tag)!));
            scroll.UpdateLayout();

            Assert.NotSame(entries[0], nav.SelectedItem);
            window.Close();
        });
    }

    [Fact]
    public void Mouse_press_on_the_page_hands_the_highlight_back_to_the_scroll_position()
    {
        WpfHarness.OnUiThread(() =>
        {
            var window = CreateWindow();
            var scroll = (ScrollViewer)window.FindName("SettingsScroll")!;
            var nav = (ListBox)window.FindName("SettingsNav")!;
            var entries = nav.Items.OfType<ListBoxItem>().ToList();

            // a navigation scroll is under way (its scroll event has not been raised yet) ...
            window.ScrollToSection(entries[6]);

            // ... and the user grabs the scrollbar and drags somewhere else
            scroll.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseDownEvent,
            });
            var other = entries[2];
            scroll.ScrollToVerticalOffset(TopOf(scroll, (FrameworkElement)window.FindName((string)other.Tag)!));
            scroll.UpdateLayout();

            Assert.Same(other, nav.SelectedItem);
            window.Close();
        });
    }

    [Fact]
    public void Scrolling_to_the_bottom_highlights_the_last_section()
    {
        WpfHarness.OnUiThread(() =>
        {
            var window = CreateWindow();
            var scroll = (ScrollViewer)window.FindName("SettingsScroll")!;
            var nav = (ListBox)window.FindName("SettingsNav")!;
            var entries = nav.Items.OfType<ListBoxItem>().ToList();

            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            scroll.UpdateLayout();
            scroll.ScrollToEnd();
            scroll.UpdateLayout();

            Assert.Same(entries[^1], nav.SelectedItem);
            window.Close();
        });
    }

    [Theory]
    [InlineData(0, 0)]       // top of the page: first section
    [InlineData(510, 1)]     // second header passed the top line
    [InlineData(1000, 2)]    // at the bottom: the short last section is visible, so it wins
    [InlineData(999.8, 2)]   // within a pixel of the bottom counts as the bottom
    [InlineData(900, 1)]     // on the last screen the line glides down, the last header not crossed yet
    [InlineData(960, 2)]     // ... and crosses it before the very bottom
    public void The_highlight_follows_the_top_line_and_the_bottom_of_the_page(double offset, int expected) =>
        Assert.Equal(expected, SettingsWindow.HighlightedSectionIndex([0, 500, 1300], offset, viewportHeight: 400, scrollableHeight: 1000.5));

    /// <summary>The real page: the last four sections cannot reach the top, so the line glides only once the
    /// last header that can (Appearance) has been scrolled to the top.</summary>
    [Theory]
    [InlineData(1360, 4)]    // Notifications at the top
    [InlineData(1500, 4)]    // still Notifications: Appearance has not reached the top yet
    [InlineData(1579, 5)]    // Appearance at the top
    [InlineData(1624, 9)]    // the very bottom: the last section
    public void The_line_does_not_glide_before_the_last_reachable_header(double offset, int expected) =>
        Assert.Equal(expected, SettingsWindow.HighlightedSectionIndex(
            [4, 379, 675, 1001, 1360, 1579, 1809, 1978, 2082, 2187], offset, viewportHeight: 672, scrollableHeight: 1624));

    [Fact]
    public void No_sections_means_nothing_to_highlight() =>
        Assert.Equal(-1, SettingsWindow.HighlightedSectionIndex([], 0, 400, 0));

    [Fact]
    public void Every_section_but_Top_has_a_target_and_Top_has_none()
    {
        Assert.Null(SettingsSections.TargetName(SettingsSection.Top));
        foreach (var section in Enum.GetValues<SettingsSection>().Where(s => s != SettingsSection.Top))
            Assert.False(string.IsNullOrEmpty(SettingsSections.TargetName(section)), section.ToString());

        Assert.Equal("AutoCleanupCard", SettingsSections.TargetName(SettingsSection.AutoCleanup));
        Assert.Equal("AutomationHeader", SettingsSections.EntryTag("AutoCleanupCard"));
        Assert.Equal("InstallHeader", SettingsSections.EntryTag("InstallHeader"));
    }

    [Fact]
    public void Opening_at_the_cleanup_plans_puts_their_card_at_the_top_and_highlights_the_automation_entry()
    {
        WpfHarness.OnUiThread(() =>
        {
            var window = CreateWindow();
            var scroll = (ScrollViewer)window.FindName("SettingsScroll")!;
            var nav = (ListBox)window.FindName("SettingsNav")!;
            var card = (FrameworkElement)window.FindName("AutoCleanupCard")!;

            window.ScrollToSection(SettingsSection.AutoCleanup);
            scroll.UpdateLayout();

            var gap = TopOf(scroll, card) - scroll.VerticalOffset;
            Assert.True(Math.Abs(gap) <= 2, $"the card sits {gap:0.#}px from the top of the page (offset {scroll.VerticalOffset:0.#} of {scroll.ScrollableHeight:0.#})");
            Assert.Equal("AutomationHeader", (string)((ListBoxItem)nav.SelectedItem).Tag);
            window.Close();
        });
    }

    [Fact]
    public void Opening_at_Top_leaves_the_page_at_the_start_with_the_first_entry_highlighted()
    {
        WpfHarness.OnUiThread(() =>
        {
            var window = CreateWindow();
            var scroll = (ScrollViewer)window.FindName("SettingsScroll")!;
            var nav = (ListBox)window.FindName("SettingsNav")!;

            // away first, so Top has something to undo
            window.ScrollToSection(SettingsSection.Install);
            scroll.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);

            window.ScrollToSection(SettingsSection.Top);
            scroll.UpdateLayout();

            Assert.Equal(0, scroll.VerticalOffset);
            Assert.Equal("ScanHeader", (string)((ListBoxItem)nav.SelectedItem).Tag);
            window.Close();
        });
    }
}
