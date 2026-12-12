using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;
using UltimateUpdater.ViewModels.Startup;
using UltimateUpdater.Views.Cleanup;
using UltimateUpdater.Views.Startup;
using UltimateUpdater.Views.Uninstall;
using Xunit.Abstractions;

namespace UltimateUpdater.Tests;

/// <summary>
/// With a thousand rows behind each big list, only the rows around the viewport get a container, at rest and
/// after scrolling to the end. Rendered offscreen at a normal window size through the real windows.
/// </summary>
[Collection(WpfRenderCollection.Name)]
[Trait("Layer", "UI")]
public class LargeListVirtualizationTests(ITestOutputHelper output)
{
    private const int Rows = 1000;
    private const int Ceiling = 100;

    private static (FrameworkElement Host, FrameworkElement Content) Detach(Window window, int width, int height)
    {
        var root = (FrameworkElement)window.Content;
        var dataContext = window.DataContext;
        window.Content = null;
        var host = new Border { Width = width, Height = height, Child = root, DataContext = dataContext };
        Layout(host, width, height);
        return (host, root);
    }

    private static void Layout(FrameworkElement host, int width, int height)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            host.Measure(new Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            host.UpdateLayout();
        }
    }

    private static void ExpandGroups(FrameworkElement host, int width, int height)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            ExpandAll(host);
            Layout(host, width, height);
        }

        static void ExpandAll(DependencyObject node)
        {
            if (node is Expander { DataContext: System.Windows.Data.CollectionViewGroup } expander)
                expander.IsExpanded = true;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                ExpandAll(VisualTreeHelper.GetChild(node, i));
        }
    }

    private static int Count<T>(DependencyObject root, Func<T, bool>? where = null) where T : DependencyObject =>
        CleanupSubsetRescanTests.Descendants<T>(root).Count(item => where?.Invoke(item) ?? true);

    private static ScrollViewer ScrollerOf(DependencyObject root, string? name = null) =>
        CleanupSubsetRescanTests.Descendants<ScrollViewer>(root)
            .First(scroller => name is null || scroller.Name == name);

    /// <summary>Scrolls to the end, lays out again and returns the realized count.</summary>
    private static int AfterScrollToEnd<T>(FrameworkElement host, int width, int height, ScrollViewer scroller,
        DependencyObject countRoot, Func<T, bool>? where = null) where T : DependencyObject
    {
        scroller.ScrollToEnd();
        Layout(host, width, height);
        scroller.ScrollToEnd();
        Layout(host, width, height);
        return Count(countRoot, where);
    }

    private static double Time(FrameworkElement host, int width, int height, Action change)
    {
        var timer = Stopwatch.StartNew();
        change();
        Layout(host, width, height);
        return timer.Elapsed.TotalMilliseconds;
    }

    [Fact]
    public void Main_updates_table_realizes_every_row_by_design()
    {
        int atRest = 0, atEnd = 0;
        double filterMs = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            var (viewModel, theme, settings) = WindowLayoutTests.CreateMainViewModel("en");
            var categories = new[] { UpdateCategory.Software, UpdateCategory.DeveloperTools, UpdateCategory.SystemAndDrivers, UpdateCategory.Games };
            var sources = new[] { "winget", "npm", "windowsupdate", "pip" };
            viewModel.Updates.AddRange(Enumerable.Range(0, Rows).Select(i => new UpdateRowViewModel(new UpdateItem
            {
                Id = $"pkg.{i:0000}",
                SourceId = sources[i % 4],
                Category = categories[i % 4],
                Name = $"Sample package {i:0000} with a name",
                InstalledVersion = "1.0." + i,
                AvailableVersion = "2.0." + i,
                Tier = SourceTier.A,
                Children = [],
            })).ToList());

            var window = new MainWindow(viewModel, theme, settings);
            var (host, content) = Detach(window, 1100, 700);
            ExpandGroups(host, 1100, 700);

            var list = WindowLayoutTests.FindByName<ListBox>(content, "UpdatesListBox")!;
            atRest = Count<ListBoxItem>(list);
            atEnd = AfterScrollToEnd<ListBoxItem>(host, 1100, 700,
                (ScrollViewer)WindowLayoutTests.FindByName<ScrollViewer>(content, "ResultsScrollViewer")!, list);
            filterMs = Time(host, 1100, 700, () => viewModel.SearchQuery = "0012");
        });

        output.WriteLine($"main table: rest={atRest} end={atEnd} filter={filterMs:0} ms");

        // Known and deliberate (see the comments on ResultsScrollViewer and UpdatesListBox in UpdatesTable.xaml):
        // the grouped table renders every row, because virtualizing a grouped list dropped rows on expand and
        // collapse. Real update lists are dozens of rows, so this only pins the behaviour and prints the cost;
        // when the table ever virtualizes, tighten this to the same Ceiling the other lists use.
        Assert.Equal(Rows, atRest);
        Assert.Equal(Rows, atEnd);
    }

    [Fact]
    public void Uninstaller_list_realizes_few_rows_for_a_thousand()
    {
        int atRest = 0, atEnd = 0;
        double filterMs = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            var listings = Enumerable.Range(0, Rows)
                .Select(i => UninstallerViewModelTests.Listing($"Sample program {i:0000}", size: (i + 1) * 1024L * 1024, version: $"1.{i}"))
                .ToArray();
            var viewModel = UninstallerViewModelTests.LoadedAsync(listings).GetAwaiter().GetResult().ViewModel;
            var window = new UninstallerWindow(viewModel);
            var (host, content) = Detach(window, 1000, 700);

            var list = WindowLayoutTests.FindByName<ListBox>(content, "RowList")!;
            atRest = Count<ListBoxItem>(list);
            atEnd = AfterScrollToEnd<ListBoxItem>(host, 1000, 700, ScrollerOf(list), list);
            filterMs = Time(host, 1000, 700, () => viewModel.SearchText = "0012");
        });

        output.WriteLine($"uninstaller: rest={atRest} end={atEnd} filter={filterMs:0} ms");
        Assert.True(atRest < Ceiling, $"{atRest} uninstaller rows realized at rest for {Rows}");
        Assert.True(atEnd < Ceiling, $"{atEnd} uninstaller rows realized after scrolling to the end for {Rows}");
    }

    private sealed class ManyStartupFixture : StartupViewModelFixture
    {
        public StartupViewModel Create(int count)
        {
            for (var i = 0; i < count; i++)
                _inventory.Apps.Add(App($"Sample app {i:0000}") with { Publisher = "Example Publisher" });
            var model = Model();
            model.HideSystemEntries = false;
            model.OpenAsync().GetAwaiter().GetResult();
            model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Apps);
            return model;
        }
    }

    [Fact]
    public void Startup_list_realizes_few_rows_for_a_thousand()
    {
        int atRest = 0, atEnd = 0;
        double filterMs = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            using var fixture = new ManyStartupFixture();
            var viewModel = fixture.Create(Rows);
            var window = new StartupWindow(viewModel);
            int width = (int)window.Width, height = (int)window.Height;
            var (host, content) = Detach(window, width, height);

            var list = WindowLayoutTests.FindByName<ListBox>(content, "RowList")!;
            atRest = Count<ListBoxItem>(list);
            atEnd = AfterScrollToEnd<ListBoxItem>(host, width, height, ScrollerOf(list), list);
            filterMs = Time(host, width, height, () => viewModel.SearchText = "0012");
        });

        output.WriteLine($"startup: rest={atRest} end={atEnd} filter={filterMs:0} ms");
        Assert.True(atRest < Ceiling, $"{atRest} startup rows realized at rest for {Rows}");
        Assert.True(atEnd < Ceiling, $"{atEnd} startup rows realized after scrolling to the end for {Rows}");
    }

    [Fact]
    public void Cleanup_entries_list_realizes_few_rows_for_a_thousand()
    {
        int atRest = 0, atEnd = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);
            foreach (var item in viewModel.Items)
                item.IsScanning = false;

            var target = viewModel.Items.First(i => i.Target.Kind == CleanupKind.Directories);
            target.Bytes = Rows * 1024L * 1024;
            target.Files = Rows;
            var stamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            target.SetEntries(Enumerable.Range(0, Rows).Select(i =>
                new CleanupEntry(@$"C:\Temp\App{i}", $"App{i}", 1024L * 1024, 1, stamp, stamp, CleanupEntryType.Cache)));

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            int width = (int)window.Width, height = (int)window.Height;
            WpfHarness.RenderWindow(window, "virt-cleanup-entries", width, height);

            var host = (FrameworkElement)VisualTreeHelper.GetParent(content);
            var scroller = ScrollerOf(content, "EntriesItemsScroll");
            Func<ContentPresenter, bool> isEntry = presenter => presenter.DataContext is CleanupEntryViewModel;
            atRest = Count(content, isEntry);
            atEnd = AfterScrollToEnd(host, width, height, scroller, content, isEntry);
        });

        output.WriteLine($"cleanup entries: rest={atRest} end={atEnd}");
        Assert.True(atRest > 0, "no cleanup entry row was realized at all, the card never opened");
        Assert.True(atRest < Ceiling, $"{atRest} cleanup entry rows realized at rest for {Rows}");
        Assert.True(atEnd < Ceiling, $"{atEnd} cleanup entry rows realized after scrolling to the end for {Rows}");
    }
}
