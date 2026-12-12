using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;
using UltimateUpdater.ViewModels.Startup;
using UltimateUpdater.Views.Startup;
using UltimateUpdater.Views.Settings;
using UltimateUpdater.Views.Cleanup;
using UltimateUpdater.Views.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>
/// Big lists stay cheap: with a thousand rows behind each table the window realizes only the rows in view, and typing
/// into the filter box re-lays the list out quickly. The timings go to the file named by <c>UU_PERF_FILE</c> when set
/// (offscreen layout, no window is shown); the assertions guard the realized-row counts.
/// </summary>
public partial class WindowLayoutTests
{
    private const int ScaleRows = 1000;
    private const int RealizedCeiling = 100;

    private static void PerfNote(string line)
    {
        var path = Environment.GetEnvironmentVariable("UU_PERF_FILE");
        if (!string.IsNullOrEmpty(path))
            File.AppendAllText(path, line + Environment.NewLine);
    }

    /// <summary>Detaches the content into a fixed-size host (as <see cref="WpfHarness.RenderWindow"/> does) and lays it out once.</summary>
    private static (FrameworkElement Host, FrameworkElement Content, double Ms) LayOutOnce(Window window, int width, int height)
    {
        var root = (FrameworkElement)window.Content;
        var dataContext = window.DataContext;
        window.Content = null;
        var host = new Border { Width = width, Height = height, Child = root, DataContext = dataContext };

        var timer = Stopwatch.StartNew();
        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        host.UpdateLayout();
        return (host, root, timer.Elapsed.TotalMilliseconds);
    }

    /// <summary>Runs one change, then the layout and binding work it queues; returns the elapsed milliseconds.</summary>
    private static double Settle(FrameworkElement host, Action change)
    {
        var timer = Stopwatch.StartNew();
        change();
        host.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        host.UpdateLayout();
        return timer.Elapsed.TotalMilliseconds;
    }

    /// <summary>Opens every category group of the table the way the app does once its headers load.</summary>
    private static void ExpandGroupExpanders(DependencyObject root)
    {
        if (root is Expander { DataContext: System.Windows.Data.CollectionViewGroup } expander)
            expander.IsExpanded = true;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            ExpandGroupExpanders(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
    }

    private static void ExpandAndSettle(FrameworkElement host)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            ExpandGroupExpanders(host);
            host.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
            host.UpdateLayout();
        }
    }

    private static int Realized<T>(DependencyObject root) where T : DependencyObject =>
        CleanupSubsetRescanTests.Descendants<T>(root).Count();

    private static double Median(IReadOnlyList<double> values) =>
        values.OrderBy(v => v).ElementAt(values.Count / 2);

    private static List<UpdateRowViewModel> ManyUpdateRows(int count)
    {
        var categories = new[] { UpdateCategory.Software, UpdateCategory.DeveloperTools, UpdateCategory.SystemAndDrivers, UpdateCategory.Games };
        var sources = new[] { "winget", "npm", "windowsupdate", "pip" };
        return Enumerable.Range(0, count)
            .Select(i => new UpdateRowViewModel(Item(
                $"pkg.{i:0000}", $"Sample package {i:0000} with a name", sources[i % 4], categories[i % 4], "1.0." + i, "2.0." + i)))
            .ToList();
    }

    /// <summary>Main table: rows realized and layout cost at three sizes, plus the cost of narrowing the list by a typed filter.</summary>
    [Theory]
    [InlineData(50)]
    [InlineData(100)]
    public void Perf_main_table_layout_and_filter(int rows)
    {
        var first = new List<double>();
        var filter = new List<double>();
        var restore = new List<double>();
        var expand = new List<double>();
        var realized = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            for (var run = 0; run < 4; run++)
            {
                var (viewModel, theme, settings) = CreateMainViewModel("en");
                viewModel.Updates.AddRange(ManyUpdateRows(rows));
                var window = new MainWindow(viewModel, theme, settings);
                var (host, content, ms) = LayOutOnce(window, 1100, 700);
                expand.Add(Settle(host, () => ExpandAndSettle(host)));
                realized = Realized<ListBoxItem>(FindByName<ListBox>(content, "UpdatesListBox")!);
                filter.Add(Settle(host, () => { viewModel.SearchQuery = "0012"; ExpandAndSettle(host); }));
                restore.Add(Settle(host, () => { viewModel.SearchQuery = string.Empty; ExpandAndSettle(host); }));
                first.Add(ms);
            }
        });

        PerfNote($"main-table rows={rows} realized={realized} firstLayout ms={string.Join('/', first.Select(v => v.ToString("0")))} median(warm)={Median(first.Skip(1).ToList()):0}"
            + $" | expand ms={string.Join('/', expand.Select(v => v.ToString("0")))} median(warm)={Median(expand.Skip(1).ToList()):0}"
            + $" | filter ms={string.Join('/', filter.Select(v => v.ToString("0")))} median(warm)={Median(filter.Skip(1).ToList()):0}"
            + $" | clear ms={string.Join('/', restore.Select(v => v.ToString("0")))} median(warm)={Median(restore.Skip(1).ToList()):0}");
    }

    [Fact]
    public void Perf_uninstaller_list_virtualizes_a_thousand_rows()
    {
        var first = new List<double>();
        var filter = new List<double>();
        var realized = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            for (var run = 0; run < 4; run++)
            {
                var listings = Enumerable.Range(0, ScaleRows)
                    .Select(i => UninstallerViewModelTests.Listing($"Sample program {i:0000}", size: (i + 1) * 1024L * 1024, version: $"1.{i}"))
                    .ToList();
                var viewModel = new UltimateUpdater.ViewModels.Uninstall.UninstallerViewModel(
                    new StaticUninstallerBackend(listings), new LoggingService());
                viewModel.LoadAsync().GetAwaiter().GetResult();
                var window = new UninstallerWindow(viewModel);
                var (host, content, ms) = LayOutOnce(window, 1000, 700);
                realized = Realized<ListBoxItem>(FindByName<ListBox>(content, "RowList")!);
                first.Add(ms);
                filter.Add(Settle(host, () => viewModel.SearchText = "0012"));
            }
        });

        PerfNote($"uninstaller rows={ScaleRows} realized={realized} firstLayout ms={string.Join('/', first.Select(v => v.ToString("0")))} median(warm)={Median(first.Skip(1).ToList()):0}"
            + $" | filter ms={string.Join('/', filter.Select(v => v.ToString("0")))} median(warm)={Median(filter.Skip(1).ToList()):0}");
        Assert.True(realized < RealizedCeiling, $"{realized} uninstaller rows realized for {ScaleRows}");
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
    public void Perf_startup_list_virtualizes_a_thousand_rows()
    {
        var first = new List<double>();
        var filter = new List<double>();
        var realized = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            for (var run = 0; run < 4; run++)
            {
                using var fixture = new ManyStartupFixture();
                var viewModel = fixture.Create(ScaleRows);
                var window = new StartupWindow(viewModel);
                var (host, content, ms) = LayOutOnce(window, (int)window.Width, (int)window.Height);
                realized = Realized<ListBoxItem>(FindByName<ListBox>(content, "RowList")!);
                first.Add(ms);
                filter.Add(Settle(host, () => viewModel.SearchText = "0012"));
            }
        });

        PerfNote($"startup rows={ScaleRows} realized={realized} firstLayout ms={string.Join('/', first.Select(v => v.ToString("0")))} median(warm)={Median(first.Skip(1).ToList()):0}"
            + $" | filter ms={string.Join('/', filter.Select(v => v.ToString("0")))} median(warm)={Median(filter.Skip(1).ToList()):0}");
        Assert.True(realized < RealizedCeiling, $"{realized} startup rows realized for {ScaleRows}");
    }

    [Fact]
    public void Perf_cleanup_detail_list_virtualizes_five_hundred_entries()
    {
        var first = new List<double>();
        var realized = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            for (var run = 0; run < 4; run++)
            {
                var logging = new LoggingService();
                var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
                var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
                WpfHarness.WaitForCleanupCatalog(viewModel);
                foreach (var item in viewModel.Items)
                    item.IsScanning = false;

                var target = viewModel.Items.First(i => i.Target.Kind == CleanupKind.Directories);
                target.Bytes = 500L * 1024 * 1024;
                target.Files = 500;
                target.SetEntries(Enumerable.Range(0, 500).Select(i =>
                    new CleanupEntry(@$"C:\Temp\App{i}", $"App{i}", 1024L * 1024, 1,
                        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), CleanupEntryType.Cache)));

                var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
                var content = (FrameworkElement)window.Content;
                var timer = Stopwatch.StartNew();
                var result = WpfHarness.RenderWindow(window, "perf-cleanup-entries", (int)window.Width, (int)window.Height);
                first.Add(timer.Elapsed.TotalMilliseconds);
                Assert.True(result.DistinctColours > 0);
                realized = CleanupSubsetRescanTests.Descendants<ContentPresenter>(content)
                    .Count(presenter => presenter.DataContext is CleanupEntryViewModel);
            }
        });

        PerfNote($"cleanup-detail entries=500 realized={realized} renderWindow(4 passes) ms={string.Join('/', first.Select(v => v.ToString("0")))} median(warm)={Median(first.Skip(1).ToList()):0}");
        Assert.True(realized < RealizedCeiling);
    }

    /// <summary>Open cost of each secondary window (construct plus first layout, offscreen) and what they keep alive.</summary>
    [Fact]
    public void Perf_secondary_windows_open_and_memory()
    {
        var results = new Dictionary<string, List<double>>();
        long workingBefore = 0, workingAfter = 0, heapBefore = 0, heapAfter = 0;

        void Measure(string name, Func<Window> create, int width, int height)
        {
            var timer = Stopwatch.StartNew();
            var window = create();
            var (host, _, _) = LayOutOnce(window, width, height);
            ExpandAndSettle(host);
            if (!results.TryGetValue(name, out var list))
                results[name] = list = [];
            list.Add(timer.Elapsed.TotalMilliseconds);
        }

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            GC.Collect();
            workingBefore = Environment.WorkingSet;
            heapBefore = GC.GetTotalMemory(true);

            var kept = new List<object>();
            for (var run = 0; run < 4; run++)
            {
                var logging = new LoggingService();
                var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
                Measure("settings", () =>
                {
                    var w = new SettingsWindow(new UltimateUpdater.ViewModels.Settings.SettingsViewModel(
                        settings, logging, new ThemeService(), new AutostartService(logging), ["winget"]));
                    kept.Add(w);
                    return w;
                }, 900, 700);
                Measure("help", () =>
                {
                    var w = new UltimateUpdater.Views.Popups.HelpWindow(new UltimateUpdater.ViewModels.Popups.HelpViewModel(
                        UltimateUpdater.Services.Help.HelpTopic.Main, logging));
                    kept.Add(w);
                    return w;
                }, 800, 700);
                Measure("cleanup", () =>
                {
                    var vm = new CleanupViewModel(new CleanupService(logging), logging, settings);
                    WpfHarness.WaitForCleanupCatalog(vm);
                    foreach (var item in vm.Items)
                        item.IsScanning = false;
                    var w = new CleanupWindow(vm) { DisplayPercent = 0 };
                    kept.Add(w);
                    return w;
                }, 1000, 800);
                Measure("uninstaller", () =>
                {
                    var listings = Enumerable.Range(0, 60).Select(i => UninstallerViewModelTests.Listing($"Program {i}", size: 1024L * 1024 * (i + 1))).ToList();
                    var vm = new UltimateUpdater.ViewModels.Uninstall.UninstallerViewModel(new StaticUninstallerBackend(listings), logging);
                    vm.LoadAsync().GetAwaiter().GetResult();
                    var w = new UninstallerWindow(vm);
                    kept.Add(w);
                    return w;
                }, 1000, 700);
                using var fixture = new ManyStartupFixture();
                Measure("startup", () =>
                {
                    var w = new StartupWindow(fixture.Create(40));
                    kept.Add(w);
                    return w;
                }, 1000, 700);
            }

            GC.Collect();
            workingAfter = Environment.WorkingSet;
            heapAfter = GC.GetTotalMemory(true);
            GC.KeepAlive(kept);
        });

        foreach (var (name, list) in results)
            PerfNote($"open {name} ms={string.Join('/', list.Select(v => v.ToString("0")))} median(warm)={Median(list.Skip(1).ToList()):0}");
        PerfNote($"memory after 4x5 windows kept alive: working set {(workingAfter - workingBefore) / 1048576.0:0.0} MB, managed heap {(heapAfter - heapBefore) / 1048576.0:0.0} MB (~per window set: /4)");
    }

    /// <summary>The view-model half of the table work alone: no window, so the cost of filtering and grouping apart from layout.</summary>
    [Theory]
    [InlineData(200)]
    [InlineData(ScaleRows)]
    public void Perf_main_view_model_filter_without_window(int rows)
    {
        var filter = new List<double>();
        var clear = new List<double>();
        var load = new List<double>();

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            for (var run = 0; run < 4; run++)
            {
                var (viewModel, _, _) = CreateMainViewModel("en");
                var timer = Stopwatch.StartNew();
                viewModel.Updates.AddRange(ManyUpdateRows(rows));
                load.Add(timer.Elapsed.TotalMilliseconds);
                timer.Restart();
                viewModel.SearchQuery = "0012";
                filter.Add(timer.Elapsed.TotalMilliseconds);
                timer.Restart();
                viewModel.SearchQuery = string.Empty;
                clear.Add(timer.Elapsed.TotalMilliseconds);
            }
        });

        PerfNote($"main-vm rows={rows} load ms={string.Join('/', load.Select(v => v.ToString("0")))} | filter ms={string.Join('/', filter.Select(v => v.ToString("0")))} | clear ms={string.Join('/', clear.Select(v => v.ToString("0")))}");
    }

    /// <summary>How heavy one realized table row is, in visual elements.</summary>
    [Fact]
    public void Perf_main_table_row_visual_weight()
    {
        var perRow = 0.0;
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            var (viewModel, theme, settings) = CreateMainViewModel("en");
            viewModel.Updates.AddRange(ManyUpdateRows(20));
            var window = new MainWindow(viewModel, theme, settings);
            var (host, content, _) = LayOutOnce(window, 1100, 700);
            ExpandAndSettle(host);
            var list = FindByName<ListBox>(content, "UpdatesListBox")!;
            var items = Realized<ListBoxItem>(list);
            var visuals = CleanupSubsetRescanTests.Descendants<DependencyObject>(list).Count();
            perRow = items == 0 ? 0 : (double)visuals / items;
            PerfNote($"main-table visual weight: {items} rows, {visuals} visuals under the list, {perRow:0} per row");
        });
    }
}
