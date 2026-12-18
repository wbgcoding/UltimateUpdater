using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The section controls of a rendered settings page, with the page panel they sit in.</summary>
    private static (SectionColumnsPanel Page, List<FrameworkElement> Sections) SettingsSections(FrameworkElement root)
    {
        var page = VisualDescendants<SectionColumnsPanel>(root).Single();
        var sections = page.Children.OfType<FrameworkElement>().Where(s => s.Visibility == Visibility.Visible).ToList();
        return (page, sections);
    }

    /// <summary>Whether the element or one of its ancestors is not shown (an unshown tree has no IsVisible).</summary>
    private static bool IsHiddenInTree(DependencyObject element)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
                return true;
        }

        return false;
    }

    private static string ElementPath(DependencyObject element)
    {
        var names = new List<string>();
        for (var node = element; node is not null && names.Count < 8; node = VisualTreeHelper.GetParent(node))
            names.Add(node.GetType().Name + (node is FrameworkElement { Name.Length: > 0 } fe ? "#" + fe.Name : ""));
        return string.Join(" < ", names);
    }

    private static Rect SectionBoundsIn(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    /// <summary>A wide settings window flows its sections in two whole columns: the left one holds the first
    /// sections, no section is cut or overlaps another, and every card stays inside its column.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Settings_window_flows_its_sections_in_two_columns_when_wide(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging);
            LocalizationService.Instance.Apply(language);
            var viewModel = new SettingsViewModel(
                settings, logging, new ThemeService(), new AutostartService(logging), ["winget"]);
            var window = new SettingsWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"settings-wide-{language}", 1900, 1000);

            var (page, sections) = SettingsSections(content);
            Assert.True(page.IsTwoColumns, $"the page stayed in one column at {page.ActualWidth:0} px");
            var middle = page.ActualWidth / 2;
            var left = sections.Where(s => SectionBoundsIn(s, page).X < middle).ToList();
            var right = sections.Where(s => SectionBoundsIn(s, page).X >= middle).ToList();
            Assert.True(left.Count >= 3 && right.Count >= 3, $"columns hold {left.Count} and {right.Count} sections: " + string.Join("; ", sections.Select(s => s.GetType().Name + " " + SectionBoundsIn(s, page))));

            // the two top headers sit on one line
            double HeaderTop(FrameworkElement section)
            {
                var header = VisualDescendants<TextBlock>(section).First(UltimateUpdater.Views.Behaviors.SettingsSearchIndexer.GetIsSectionHeader);
                return header.TranslatePoint(new Point(0, 0), page).Y;
            }
            Assert.True(Math.Abs(HeaderTop(left[0]) - HeaderTop(right[0])) < 0.5,
                $"top headers at {HeaderTop(left[0]):0.#} and {HeaderTop(right[0]):0.#}");

            // section order: the left column is a prefix of the sections, the right one the rest
            Assert.Equal(sections.Take(left.Count), left);
            Assert.Equal(sections.Skip(left.Count), right);

            var columnWidth = (page.ActualWidth - SectionColumnsPanel.ColumnGap) / 2;
            foreach (var section in sections)
            {
                var bounds = SectionBoundsIn(section, page);
                Assert.True(Math.Abs(bounds.Width - columnWidth) < 1, $"{section.GetType().Name} is {bounds.Width:0.#} wide, not {columnWidth:0.#}");
                Assert.True(bounds.Left >= -0.5 && bounds.Right <= page.ActualWidth + 0.5, $"{section.GetType().Name} sticks out of the page: {bounds}");
            }

            // no two sections overlap
            for (var i = 0; i < sections.Count; i++)
            {
                for (var j = i + 1; j < sections.Count; j++)
                {
                    var a = SectionBoundsIn(sections[i], page);
                    var b = SectionBoundsIn(sections[j], page);
                    a.Inflate(-0.5, -0.5);
                    Assert.False(a.IntersectsWith(b), $"{sections[i].GetType().Name} {a} overlaps {sections[j].GetType().Name} {b}");
                }
            }

            // no card is clipped by its section or reaches into the other column
            foreach (var section in sections)
            {
                var column = SectionBoundsIn(section, page);
                foreach (var card in VisualDescendants<Border>(section).Where(b => b.ActualWidth > 0 && b.ActualHeight > 0 && !IsHiddenInTree(b)))
                {
                    var bounds = SectionBoundsIn(card, page);
                    Assert.True(bounds.Left >= column.Left - 0.5 && bounds.Right <= column.Right + 0.5,
                        $"a card of {section.GetType().Name} leaves its column: {bounds} vs {column}; {ElementPath(card)}");
                }
            }

            // the columns come out about equally tall: the shorter one holds at least 60 % of the taller
            double Bottom(IEnumerable<FrameworkElement> column) => column.Max(s => SectionBoundsIn(s, page).Bottom);
            var tall = Math.Max(Bottom(left), Bottom(right));
            var short_ = Math.Min(Bottom(left), Bottom(right));
            Assert.True(short_ >= tall * 0.6, $"unbalanced columns: {Bottom(left):0} and {Bottom(right):0}");

            // a Tab walks the sections in order, so the left column comes before the right one
            Assert.Equal(sections, page.Children.OfType<FrameworkElement>().Where(s => s.Visibility == Visibility.Visible));
        });

        AssertRendered(result);
    }

    /// <summary>At the default size, and anywhere under the threshold, the page stays one column as before.</summary>
    [Theory]
    [InlineData(800)]
    [InlineData(1400)]
    public void Settings_window_keeps_one_column_under_the_width_threshold(int width)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, scroll, _) = LayOutSettingsWindow(width);
            var (page, sections) = SettingsSections(VisualRoot(scroll));
            Assert.False(page.IsTwoColumns);
            Assert.True(page.ActualWidth < SectionColumnsPanel.TwoColumnMinWidth, $"page is {page.ActualWidth:0} px wide");
            double previousBottom = 0;
            foreach (var section in sections)
            {
                var bounds = SectionBoundsIn(section, page);
                Assert.True(bounds.Left < 0.5, $"{section.GetType().Name} is indented in one column: {bounds}");
                Assert.True(Math.Abs(bounds.Width - page.ActualWidth) < 1, $"{section.GetType().Name} is {bounds.Width:0.#} wide of {page.ActualWidth:0.#}");
                Assert.True(bounds.Top >= previousBottom - 0.5, $"{section.GetType().Name} overlaps the section above it");
                previousBottom = bounds.Bottom;
            }

            window.Close();
        });
    }

    /// <summary>From the threshold on, the page takes two columns; one pixel less, one column.</summary>
    [Fact]
    public void Settings_page_switches_to_two_columns_at_the_threshold()
    {
        Assert.False(SectionColumnsPanel.UsesTwoColumns(SectionColumnsPanel.TwoColumnMinWidth - 1));
        Assert.True(SectionColumnsPanel.UsesTwoColumns(SectionColumnsPanel.TwoColumnMinWidth));
        Assert.False(SectionColumnsPanel.UsesTwoColumns(double.PositiveInfinity));
    }

    /// <summary>In two columns, picking a section in the right column scrolls its header to the top of the page,
    /// and back at the top the highlight returns to the first section: of the headers sharing the top line the
    /// one in the left column wins.</summary>
    [Fact]
    public void Settings_window_navigation_works_in_two_columns()
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            LocalizationService.Instance.Apply("en");
            var viewModel = new SettingsViewModel(settings, logging, new ThemeService(), new AutostartService(logging), ["winget"]);
            var (window, scroll, nav) = LayOutSettingsWindow(viewModel, 1900, w => w.Height = 1000);
            var (page, _) = SettingsSections(VisualRoot(scroll));
            Assert.True(page.IsTwoColumns);
            Assert.True(scroll.ScrollableHeight > 100, "the wide page does not scroll");

            var entries = nav.Items.OfType<ListBoxItem>().ToList();
            var starts = entries.Select(e => (Entry: e, Element: (FrameworkElement)window.FindName((string)e.Tag)!)).ToList();

            // at the top two headers share the first line (one per column); the left one is the highlighted one
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight);
            scroll.UpdateLayout();
            scroll.ScrollToVerticalOffset(0);
            scroll.UpdateLayout();
            Assert.Same(entries[0], nav.SelectedItem);

            // a header in the right column below the first line: scrolled to the top, its entry is the highlighted one
            var target = starts
                .Where(x => SectionBoundsIn(x.Element, page).X > page.ActualWidth / 2 && SectionBoundsIn(x.Element, page).Top > 100
                            && SectionBoundsIn(x.Element, page).Top < scroll.ScrollableHeight - 5)
                .ToList();
            Assert.NotEmpty(target);
            var (entry, header) = target[0];
            scroll.ScrollToVerticalOffset(SectionBoundsIn(header, page).Top);
            scroll.UpdateLayout();
            Assert.Same(entry, nav.SelectedItem);

            // picking it in the list scrolls it to the top as well
            scroll.ScrollToVerticalOffset(0);
            scroll.UpdateLayout();
            nav.SelectedItem = entries[0];
            nav.SelectedItem = entry;
            var deadline = DateTime.UtcNow + SettingsLayoutWait;
            while (Math.Abs(scroll.VerticalOffset - SectionBoundsIn(header, page).Top) > 1.5 && DateTime.UtcNow < deadline)
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                    System.Windows.Threading.DispatcherPriority.Background, new Action(() => { }));
                scroll.UpdateLayout();
                System.Threading.Thread.Sleep(20);
            }

            Assert.True(Math.Abs(scroll.VerticalOffset - SectionBoundsIn(header, page).Top) <= 1.5,
                $"the header sits at {SectionBoundsIn(header, page).Top:0.#} but the page is scrolled to {scroll.VerticalOffset:0.#}");
            window.Close();
        });
    }
}
