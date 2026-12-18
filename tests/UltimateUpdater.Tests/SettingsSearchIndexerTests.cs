using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Tests;

/// <summary>The settings page is indexed by walking its own tree, so a card added later is found without code.
/// The expected numbers here come from the styles themselves, a count independent of the attached property.</summary>
[Trait("Layer", "UI")]
[Collection("wpf")]
public class SettingsSearchIndexerTests
{
    private static IEnumerable<DependencyObject> LogicalTree(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
        {
            foreach (var descendant in LogicalTree(child))
                yield return descendant;
        }
    }

    private static (SettingsWindow Window, ScrollViewer Scroll, IReadOnlyList<SettingsSearchEntry> Entries) IndexedWindow()
    {
        var (window, scroll, _) = WindowLayoutTests.LayOutSettingsWindow(800);
        window.RebuildSearch();
        return (window, scroll, window.SearchEntries);
    }

    [Fact]
    public void Every_card_title_is_indexed()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (_, scroll, entries) = IndexedWindow();

            var titles = LogicalTree((DependencyObject)scroll.Content)
                .OfType<TextBlock>()
                .Where(block => ReferenceEquals(block.Style, block.TryFindResource("CardTitle")))
                .Where(block => !Equals(block.ReadLocalValue(SettingsSearchIndexer.IsCardTitleProperty), false))
                .ToList();

            Assert.NotEmpty(titles);
            var missing = titles.Select(t => t.Text).Except(entries.Select(e => e.Title)).ToList();
            Assert.True(missing.Count == 0, "card titles not indexed: " + string.Join(", ", missing));
            Assert.Equal(titles.Count, entries.Count);
            Assert.All(entries, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Title), "an entry has an empty title"));
            Assert.All(entries, entry => Assert.IsType<Border>(entry.Anchor));
        });
    }

    [Fact]
    public void Every_entry_has_a_section()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (_, _, entries) = IndexedWindow();

            Assert.NotEmpty(entries);
            Assert.All(entries, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Section), $"'{entry.Title}' has no section"));
        });
    }

    [Fact]
    public void Automation_section_is_indexed()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, _, entries) = IndexedWindow();

            var header = ((TextBlock)window.FindName("AutomationHeader")!).Text;
            Assert.False(string.IsNullOrWhiteSpace(header));
            Assert.Contains(entries, entry => entry.Section == header);
        });
    }

    [Fact]
    public void An_entry_carries_the_description_of_its_card()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (_, _, entries) = IndexedWindow();

            Assert.Contains(entries, entry => entry.Text.Length > 20);
        });
    }

    [Fact]
    public void Escape_clears_the_typed_text_and_then_lets_the_window_close()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, _, _) = IndexedWindow();
            var box = window.SettingsSearchBox;

            Assert.False(window.HandleSearchEscape());
            box.Text = "restore";
            Assert.True(window.HandleSearchEscape());
            Assert.Equal(string.Empty, box.Text);
            Assert.False(window.HandleSearchEscape());
        });
    }
}
