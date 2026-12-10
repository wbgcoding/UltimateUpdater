using UltimateUpdater.Models.Settings;
using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using UltimateUpdater.Views.Uninstall;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    private sealed class StaticUninstallerBackend(IReadOnlyList<UninstallListing> listings) : IUninstallerBackend
    {
        public Task<IReadOnlyList<UninstallListing>> ListAsync(CancellationToken cancellationToken) => Task.FromResult(listings);

        public UninstallRunner CreateRunner(Func<InstalledProgramEntry, UninstallPlan> plan) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<UninstallLeftoverGroup>> FindLeftoversAsync(
            IReadOnlyList<InstalledProgramEntry> removed, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<UninstallLeftoverGroup>>([]);

        public Task<UninstallLeftoverResult> RemoveLeftoversAsync(
            IReadOnlyList<UninstallLeftoverGroup> groups, CancellationToken cancellationToken) =>
            Task.FromResult(new UninstallLeftoverResult(0, 0, 0));

        public UninstallBackupMode BackupMode => UninstallBackupMode.Off;

        public Task<UninstallRestorePointResult> CreateRestorePointAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new UninstallRestorePointResult(UninstallRestorePointOutcome.Created));

        public void RecordRemoved(InstalledProgramEntry entry)
        {
        }
    }

    /// <summary>A realistic inventory: ordinary rows, long names and publishers, a Risky driver, an own-window setup, a row that cannot be removed.</summary>
    private static UninstallerViewModel CreateUninstallerViewModel()
    {
        var listings = new List<UninstallListing>
        {
            UninstallerViewModelTests.Listing("Mozilla Firefox (x64 de)", size: 280L * 1024 * 1024, installed: new DateOnly(2026, 3, 2), version: "142.0.1", publisher: "Mozilla"),
            UninstallerViewModelTests.Listing("Microsoft Visual Studio Community 2022 with every workload installed", size: 9L * 1024 * 1024 * 1024, installed: new DateOnly(2025, 11, 20), version: "17.14.36203.30", publisher: "Microsoft Corporation"),
            UninstallerViewModelTests.Listing("Some Setup With Its Own Window", CleanupRiskLevel.Considered, UninstallRiskReason.Interactive, installed: new DateOnly(2024, 6, 1)),
            UninstallerViewModelTests.Listing("Chipset Device Software", CleanupRiskLevel.Risky, UninstallRiskReason.Hardware, size: 12L * 1024 * 1024, publisher: "Intel Corporation"),
            UninstallerViewModelTests.Listing("Uninstall Itself", CleanupRiskLevel.Considered, UninstallRiskReason.Own, runnable: false, selectable: false),
            UninstallerViewModelTests.Listing("Git.Git", kind: UninstallEntryKind.Package, size: 330L * 1024 * 1024, version: "2.51.0"),
            UninstallerViewModelTests.Listing("NVIDIA Graphics Driver 581.29", CleanupRiskLevel.Risky, UninstallRiskReason.Driver, kind: UninstallEntryKind.Driver, publisher: "NVIDIA"),
            UninstallerViewModelTests.Listing("KB5063878", CleanupRiskLevel.Risky, UninstallRiskReason.Update, kind: UninstallEntryKind.WindowsUpdate),
        };
        var game = UninstallerViewModelTests.Listing("Apex Legends", CleanupRiskLevel.Safe, UninstallRiskReason.Game, size: 61L * 1024 * 1024 * 1024, publisher: "Electronic Arts");
        listings.Add(game with { Entry = game.Entry with { IsGame = true } });

        var viewModel = new UninstallerViewModel(new StaticUninstallerBackend(listings), new LoggingService());
        viewModel.LoadAsync().GetAwaiter().GetResult();
        viewModel.HideUnavailable = false;
        viewModel.ShowSystemEntries = true;

        return viewModel;
    }

    private static void AssertUninstallerLaidOut(FrameworkElement content, UninstallerWindow window)
    {
        foreach (var name in new[] { "UninstallButton", "SearchBox", "FilterButton", "SearchLeftoversButton", "RefreshButton", "ListMenuButton" })
        {
            var element = FindByName<FrameworkElement>(content, name);
            Assert.NotNull(element);
            Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
            var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
            Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
            Assert.True(origin.Y >= 0 && origin.Y + element.ActualHeight <= content.ActualHeight + 0.5, $"{name} leaves the window vertically");
        }

        // The search box gets at least its own MinWidth; a crowded toolbar squeezed it until the placeholder was cut off.
        // MinWidth alone keeps ActualWidth up while the grid column clips the box, so the column's width is what counts.
        var search = FindByName<FrameworkElement>(content, "SearchBox")!;
        var column = ((System.Windows.Controls.Grid)search.Parent).ColumnDefinitions[System.Windows.Controls.Grid.GetColumn(search)].ActualWidth;
        Assert.True(column >= search.MinWidth - 0.5, $"SearchBox gets {column:0} of its {search.MinWidth:0} px");

        // The search and the toolbar buttons sit side by side without touching.
        var chips = new[] { "SearchBox", "FilterButton", "SearchLeftoversButton", "RefreshButton", "ListMenuButton" }
            .Select(name => FindByName<FrameworkElement>(content, name)!)
            .Select(element => (Left: element.TransformToAncestor(content).Transform(new Point(0, 0)).X, Right: element.TransformToAncestor(content).Transform(new Point(0, 0)).X + element.ActualWidth))
            .ToList();
        for (var i = 1; i < chips.Count; i++)
            Assert.True(chips[i - 1].Right <= chips[i].Left + 0.5, $"toolbar item {i} overlaps the one before it");
    }

    [Theory]
    [InlineData("de", "dark")]
    [InlineData("de", "light")]
    [InlineData("en", "dark")]
    [InlineData("en", "light")]
    public void Uninstaller_window_renders_with_all_sections(string language, string theme)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var window = new UninstallerWindow(CreateUninstallerViewModel());
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-{theme}-{language}", (int)window.Width, (int)window.Height);
            AssertUninstallerLaidOut(content, window);
            var header = FindByName<Grid>(content, "TableHeader");
            var lastUsed = FindByName<TextBlock>(content, "LastUsedCell");
            Assert.NotNull(header);
            Assert.NotNull(lastUsed);
            Assert.Equal(108d, header.ColumnDefinitions[4].ActualWidth);
            Assert.Equal(108d, ((Grid)lastUsed.Parent).ColumnDefinitions[4].ActualWidth);
            Assert.Equal(Visibility.Visible, lastUsed.Visibility);
        });

        AssertRendered(result);
    }

    /// <summary>The window at its minimum width and height, with a selected row and the footer visible.</summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Uninstaller_window_at_its_minimum_size_renders(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("dark");

            var viewModel = CreateUninstallerViewModel();
            viewModel.AllRows.First(row => row.Selectable && !row.IsRisky).IsSelected = true;
            var window = new UninstallerWindow(viewModel);
            Assert.Equal(900d, window.MinWidth);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-narrow-{language}", (int)window.MinWidth, (int)window.MinHeight);
            AssertUninstallerLaidOut(content, window);
        });

        AssertRendered(result);
    }

    /// <summary>The "Suggested" filter on: the thin note under the toolbar shows and only the suggested rows are left.</summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Uninstaller_window_with_the_suggested_filter_renders(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("dark");

            const string uninstall = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\";
            UninstallListing Launcher(string key, string location) =>
                UninstallerViewModelTests.Listing("Apex Legends", size: 60L * 1024 * 1024 * 1024) with
                {
                    Entry = UninstallerViewModelTests.Listing("Apex Legends").Entry with { Key = uninstall + key, InstallLocation = location },
                };

            var listings = new List<UninstallListing>
            {
                Launcher("Steam App 7", @"D:\Steam\steamapps\common\Apex Legends"),
                Launcher("{D7FBF176-1111-2222-3333-444455556666}", @"D:\EA Games\Apex Legends"),
                UninstallerViewModelTests.Listing("Mozilla Firefox (x64 de)", size: 280L * 1024 * 1024, publisher: "Mozilla"),
            };
            var viewModel = new UninstallerViewModel(new StaticUninstallerBackend(listings), new LoggingService());
            viewModel.LoadAsync().GetAwaiter().GetResult();
            viewModel.SuggestionsReady.GetAwaiter().GetResult();
            viewModel.ApplyFilter(viewModel.Filter with { SuggestedOnly = true });

            var window = new UninstallerWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-suggested-{language}", (int)window.Width, (int)window.Height);
            AssertUninstallerLaidOut(content, window);

            var note = FindByName<TextBlock>(content, "SuggestedNote");
            Assert.NotNull(note);
            Assert.Equal(Visibility.Visible, note.Visibility);
            Assert.True(note.ActualHeight > 0, "the suggested note was not laid out");
            Assert.Equal(["Apex Legends", "Apex Legends"], viewModel.ActiveSection.Rows.Select(row => row.Name));
        });

        AssertRendered(result);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Uninstaller_window_at_900_px_keeps_name_risk_and_checkboxes_inside(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("dark");

            var window = new UninstallerWindow(CreateUninstallerViewModel());
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-columns-900-{language}", 900, (int)window.MinHeight);
            AssertUninstallerLaidOut(content, window);

            var header = FindByName<Grid>(content, "TableHeader");
            var rowCheck = FindByName<CheckBox>(content, "RowCheckBox");
            var headerCheck = FindByName<CheckBox>(content, "HeaderCheck");
            var name = FindByName<Grid>(content, "ProgramNameCell");
            var risk = FindByName<ContentControl>(content, "RiskCell");
            Assert.NotNull(header);
            Assert.NotNull(rowCheck);
            Assert.NotNull(headerCheck);
            Assert.NotNull(name);
            Assert.NotNull(risk);

            Rect Bounds(FrameworkElement element)
            {
                var rect = element.TransformToAncestor(content)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                Assert.True(rect.Width > 0 && rect.Height > 0, $"{element.Name} was not laid out");
                Assert.True(rect.Left >= 0 && rect.Right <= content.ActualWidth + 0.5
                    && rect.Top >= 0 && rect.Bottom <= content.ActualHeight + 0.5, $"{element.Name} leaves the window");
                return rect;
            }

            var checkBounds = Bounds(rowCheck);
            Bounds(headerCheck);
            var nameBounds = Bounds(name);
            var riskBounds = Bounds(risk);
            Assert.True(nameBounds.Width >= 200, $"the name cell is only {nameBounds.Width:0} px wide");
            Assert.True(checkBounds.Right <= nameBounds.Left + 0.5, "the checkbox overlaps the name cell");
            Assert.True(nameBounds.Right <= riskBounds.Left, "the name cell overlaps the risk badge");
            Assert.Equal(0d, header.ColumnDefinitions[3].ActualWidth);
            Assert.Equal(0d, header.ColumnDefinitions[4].ActualWidth);
            Assert.Equal(0d, ((Grid)name.Parent).ColumnDefinitions[3].ActualWidth);
            Assert.Equal(0d, ((Grid)name.Parent).ColumnDefinitions[4].ActualWidth);
            Assert.Equal(Visibility.Collapsed, FindByName<TextBlock>(content, "InstalledCell")!.Visibility);
            Assert.Equal(Visibility.Collapsed, FindByName<TextBlock>(content, "LastUsedCell")!.Visibility);
        });

        AssertRendered(result);
    }

    [Fact]
    public async Task Uninstaller_window_dims_rows_of_a_saved_list_until_confirmed()
    {
        var releaseFreshList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task open = Task.CompletedTask;
        TextBlock? name = null;
        CheckBox? check = null;
        RenderResult? result = null;
        var lines = new List<string>();
        try
        {
            WpfHarness.OnUiThread(() =>
            {
                LocalizationService.Instance.Apply("en");
                ApplyTheme("dark");

                var listing = UninstallerViewModelTests.Listing("Saved Program");
                var backend = new UninstallerViewModelTests.FakeBackend(listing)
                {
                    Cached = new UninstallCachedListing([listing], DateTimeOffset.UtcNow),
                    ListGate = releaseFreshList.Task,
                };
                var viewModel = new UninstallerViewModel(backend, new LoggingService(lines.Add));
                open = viewModel.OpenAsync();
                var row = Assert.Single(viewModel.AllRows);
                Assert.False(row.IsVerified);

                var window = new UninstallerWindow(viewModel);
                var content = (FrameworkElement)window.Content;
                result = WpfHarness.RenderWindow(window, "uninstaller-saved-list", (int)window.Width, (int)window.Height);
                name = Assert.Single(FindAllDescendants<TextBlock>(content).Where(text => text.Text == listing.Entry.Name));
                check = FindByName<CheckBox>(content, "RowCheckBox");
                Assert.NotNull(check);
                Assert.True(name.ActualWidth > 0 && check.ActualWidth > 0);
                Assert.Equal(0.55, name.Foreground.Opacity * EffectiveOpacity(name), 3);
                Assert.Equal(1.0, EffectiveOpacity(check), 3);
            });
        }
        finally
        {
            releaseFreshList.SetResult();
            await open.WaitAsync(TimeSpan.FromSeconds(10));
        }

        WpfHarness.OnUiThread(() =>
        {
            Assert.True(Assert.IsType<UninstallRowViewModel>(name!.DataContext).IsVerified);
            Assert.Equal(1.0, name.Foreground.Opacity * EffectiveOpacity(name), 3);
            Assert.Equal(1.0, EffectiveOpacity(check!), 3);
            var preview = Assert.Single(lines.Where(line => line.Contains("Uninstaller: list from the saved copy shown after")));
            var fresh = Assert.Single(lines.Where(line => line.Contains("Uninstaller: fresh list confirmed after")));
            Assert.Matches(@"after \d+ ms$", preview);
            Assert.Matches(@"after \d+ ms$", fresh);
            Assert.True(lines.IndexOf(preview) < lines.IndexOf(fresh));
        });

        AssertRendered(result);

        static double EffectiveOpacity(UIElement element)
        {
            var opacity = 1.0;
            for (DependencyObject? node = element; node is not null; node = System.Windows.Media.VisualTreeHelper.GetParent(node))
            {
                if (node is UIElement visual)
                    opacity *= visual.Opacity;
            }

            return opacity;
        }
    }

    /// <summary>The restore point step's line above the footer, in both languages, running and reused.</summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Uninstaller_window_shows_the_restore_point_line(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("dark");

            var viewModel = CreateUninstallerViewModel();
            viewModel.RestorePointText = string.Format(
                LocalizationService.Instance["UninstallerRestorePointReused"], new DateTime(2026, 3, 2, 14, 30, 0).ToString("g", System.Globalization.CultureInfo.CurrentUICulture));
            var window = new UninstallerWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-restorepoint-{language}", (int)window.MinWidth, (int)window.MinHeight);
            var line = FindByName<FrameworkElement>(content, "RestorePointLine");
            Assert.NotNull(line);
            Assert.True(line!.ActualWidth > 0 && line.ActualHeight > 0, "the restore point line was not laid out");
        });

        AssertRendered(result);
    }

    /// <summary>Rows in every state a run can leave them in, plus a selection with a Risky row.</summary>
    [Fact]
    public void Uninstaller_window_shows_every_row_state()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");
            ApplyTheme("dark");

            var viewModel = CreateUninstallerViewModel();
            var states = new[]
            {
                UninstallRowState.Removed, UninstallRowState.Failed, UninstallRowState.NeedsRestart, UninstallRowState.NotStarted,
                UninstallRowState.Running, UninstallRowState.Waiting,
            };
            var index = 0;
            foreach (var row in viewModel.AllRows.Where(row => row.Selectable).Take(states.Length))
            {
                row.State = states[index++];
                if (row.State == UninstallRowState.Failed)
                    row.Reason = "Das Programm hat den Fehlercode 1603 gemeldet.";
            }

            var window = new UninstallerWindow(viewModel);
            result = WpfHarness.RenderWindow(window, "uninstaller-states-de", (int)window.Width, (int)window.Height);
        });

        AssertRendered(result);
    }

    /// <summary>After a run: the summary line, at the default and the minimum size.</summary>
    [Theory]
    [InlineData("de", "dark", false)]
    [InlineData("de", "light", false)]
    [InlineData("en", "dark", false)]
    [InlineData("de", "dark", true)]
    [InlineData("en", "light", true)]
    public void Uninstaller_window_after_a_run_shows_the_summary(string language, string theme, bool narrow)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var viewModel = CreateUninstallerViewModel();
            var rows = viewModel.AllRows.Where(row => row.Selectable && !row.IsRisky).Take(3).ToList();
            rows[0].State = UninstallRowState.Removed;
            rows[1].State = UninstallRowState.Failed;
            rows[1].Reason = "Das Programm hat den Fehlercode 1603 gemeldet.";
            rows[2].State = UninstallRowState.NeedsRestart;
            viewModel.LeftoversRemoved = 2;
            viewModel.RunFinished = true;

            var window = new UninstallerWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            var width = narrow ? (int)window.MinWidth : (int)window.Width;
            var height = narrow ? (int)window.MinHeight : (int)window.Height;
            result = WpfHarness.RenderWindow(window, $"uninstaller-finished-{theme}-{language}{(narrow ? "-narrow" : string.Empty)}", width, height);
            AssertUninstallerLaidOut(content, window);
            foreach (var name in new[] { "SummaryLine" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
                var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
                Assert.True(origin.Y + element.ActualHeight <= content.ActualHeight + 0.5, $"{name} leaves the window vertically");
            }
        });

        AssertRendered(result);
    }

    /// <summary>The confirmation of a Risky selection: the acknowledge checkbox shows and the confirm button waits for it.</summary>
    [Fact]
    public void Confirmation_with_an_acknowledge_checkbox_renders_and_keeps_its_buttons_inside()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");
            ApplyTheme("dark");

            var viewModel = new UninstallConfirmViewModel(
                [
                    UninstallConfirmRow("Chipset Device Software", CleanupRiskLevel.Risky, UninstallRiskReason.Hardware, 12L * 1024 * 1024),
                    UninstallConfirmRow("NVIDIA Graphics Driver 581.29", CleanupRiskLevel.Risky, UninstallRiskReason.Driver, null),
                    UninstallConfirmRow("Mozilla Firefox (x64 de)", CleanupRiskLevel.Safe, UninstallRiskReason.Ordinary, 280L * 1024 * 1024),
                ],
                restorePointWanted: true);
            var window = new UninstallConfirmWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, "uninstaller-confirm-de", 540, 500);

            Assert.False(window.ConfirmButton.IsEnabled);
            viewModel.Acknowledged = true;
            Assert.True(viewModel.CanConfirm);
            var row = window.ButtonRow;
            var bottom = row.TransformToAncestor(content).Transform(new Point(0, 0)).Y + row.ActualHeight;
            Assert.True(bottom <= content.ActualHeight + 0.5, "the button row is clipped below the window");
        });

        AssertRendered(result);
    }

    /// <summary>The confirmation in both languages and themes: few rows, and many rows folded behind the expander; nothing leaves the window.</summary>
    [Theory]
    [InlineData("de", "dark", 3)]
    [InlineData("de", "light", 3)]
    [InlineData("en", "dark", 3)]
    [InlineData("en", "light", 3)]
    [InlineData("de", "dark", 10)]
    [InlineData("de", "light", 10)]
    [InlineData("en", "dark", 10)]
    [InlineData("en", "light", 10)]
    public void Uninstall_confirmation_renders_and_fits_its_content(string language, string theme, int rowCount)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var rows = new List<UninstallRowViewModel>
            {
                UninstallConfirmRow("Mozilla Firefox (x64 de)", CleanupRiskLevel.Safe, UninstallRiskReason.Ordinary, 280L * 1024 * 1024),
                UninstallConfirmRow("Microsoft Visual Studio Community 2022 with every workload installed", CleanupRiskLevel.Safe, UninstallRiskReason.Ordinary, 9L * 1024 * 1024 * 1024),
                UninstallConfirmRow("Some Setup With Its Own Window", CleanupRiskLevel.Considered, UninstallRiskReason.Interactive, null, interactive: true),
            };
            for (var index = rows.Count; index < rowCount; index++)
                rows.Add(UninstallConfirmRow($"Program number {index + 1}", CleanupRiskLevel.Safe, UninstallRiskReason.Ordinary, (index + 1) * 10L * 1024 * 1024));

            var viewModel = new UninstallConfirmViewModel(rows, restorePointWanted: true);
            var window = new UninstallConfirmWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-confirm-{rowCount}-{language}-{theme}", 540, 560);

            Assert.Equal(rowCount > UninstallConfirmViewModel.CollapsedRowCount, viewModel.HasMore);
            foreach (var name in new[] { "ListCard", "ButtonRow", "ConfirmButton", "CancelButton", "SummaryLine", "RestorePointLine" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
                var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
                Assert.True(origin.Y + element.ActualHeight <= content.ActualHeight + 0.5, $"{name} leaves the window vertically");
            }

            // Collapsed, the folded rows are not part of the picture.
            Assert.False(window.MoreExpander.IsExpanded);
        });

        AssertRendered(result);
    }

    /// <summary>The square a checkbox draws its tick in: the first template border of box size.</summary>
    private static FrameworkElement? FirstBoxBorder(DependencyObject box)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(box); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(box, i);
            if (child is Border { ActualWidth: >= 14 } border)
                return border;

            if (FirstBoxBorder(child) is { } found)
                return found;
        }

        return null;
    }

    /// <summary>Every checkbox of a leftover list lies fully inside the visible, clipped area of its scroll viewer, corners included.</summary>
    private static int AssertCheckBoxesUnclipped(DependencyObject root)
    {
        var boxes = new List<CheckBox>();
        void Collect(DependencyObject parent)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is CheckBox box && box.ActualWidth > 0 && box.DataContext is UninstallLeftoverItemViewModel)
                    boxes.Add(box);
                Collect(child);
            }
        }

        Collect(root);
        var checkedCount = 0;
        foreach (var box in boxes)
        {
            DependencyObject? up = box;
            ScrollViewer? scroll = null;
            while (up is not null && scroll is null)
            {
                up = System.Windows.Media.VisualTreeHelper.GetParent(up);
                scroll = up as ScrollViewer;
            }

            Assert.NotNull(scroll);
            var visible = new Rect(0, 0, scroll!.ActualWidth, scroll.ActualHeight);
            var glyph = FirstBoxBorder(box);
            Assert.NotNull(glyph);
            var inner = new Rect(0, 0, glyph!.ActualWidth, glyph.ActualHeight);
            var own = glyph.TransformToAncestor(box).TransformBounds(inner);
            Assert.True(own.Left >= -0.5 && own.Right <= box.ActualWidth + 0.5, $"the checkbox draws at {own} outside its own {box.ActualWidth} px cell");
            var shape = glyph.TransformToAncestor(scroll).TransformBounds(inner);
            if (shape.Bottom <= 0 || shape.Top >= visible.Height)
                continue;

            checkedCount++;
            Assert.True(shape.Left >= 0 && shape.Right <= visible.Width, $"a checkbox at {shape} leaves the visible area {visible}");
            if (scroll.Clip is { } clip)
            {
                foreach (var corner in new[] { shape.TopLeft, shape.TopRight, shape.BottomLeft, shape.BottomRight })
                    Assert.True(clip.FillContains(corner), $"the clip cuts the checkbox corner {corner}");
            }
        }

        return checkedCount;
    }

    /// <summary>The progress window after a run: every row state, a failure with its detail, the notes and the buttons, at the default and the minimum size.</summary>
    [Theory]
    [InlineData("de", "dark", false)]
    [InlineData("de", "light", true)]
    [InlineData("en", "dark", true)]
    [InlineData("en", "light", false)]
    public void Uninstall_progress_window_renders_and_keeps_its_parts_inside(string language, string theme, bool narrow)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var owner = CreateUninstallerViewModel();
            var rows = owner.AllRows.Where(row => row.Selectable && !row.IsRisky).Take(5).ToList();
            rows[0].State = UninstallRowState.Removed;
            rows[1].State = UninstallRowState.Failed;
            rows[1].Reason = "Das Programm hat den Fehlercode 1603 gemeldet.";
            rows[1].ResultDetail = "Error 1603: a fatal error occurred during installation.";
            rows[2].State = UninstallRowState.NeedsRestart;
            rows[3].State = UninstallRowState.NotStarted;
            rows[4].State = UninstallRowState.Waiting;
            owner.RestorePointText = "Restore point created.";
            var progress = new UninstallProgressViewModel(owner, rows);

            var window = new UninstallProgressWindow(progress);
            var content = (FrameworkElement)window.Content;
            var width = narrow ? (int)window.MinWidth : (int)window.Width;
            var height = narrow ? (int)window.MinHeight : (int)window.Height;
            result = WpfHarness.RenderWindow(window, $"uninstall-progress-{theme}-{language}{(narrow ? "-narrow" : string.Empty)}", width, height);

            foreach (var name in new[] { "HeaderLine", "ListCard", "NeedsRestartLine", "ButtonRow", "CloseButton" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
                var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
                Assert.True(origin.Y + element.ActualHeight <= content.ActualHeight + 0.5, $"{name} leaves the window vertically");
            }

            progress.Dispose();
        });

        AssertRendered(result);
    }

    /// <summary>The restart panel under the result: the warning and both buttons sit inside the window, "Restart now" is not the default button, and "Later" collapses the panel.</summary>
    [Theory]
    [InlineData("dark", false)]
    [InlineData("light", true)]
    [InlineData("dark", true)]
    [InlineData("light", false)]
    [Trait("Layer", "UI")]
    public void Uninstall_progress_window_shows_the_restart_panel(string theme, bool narrow)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme(theme);

            var owner = CreateUninstallerViewModel();
            owner.RestartRequest = _ => Task.CompletedTask;
            var rows = owner.AllRows.Where(row => row.Selectable && !row.IsRisky).Take(3).ToList();
            rows[0].State = UninstallRowState.Removed;
            rows[1].State = UninstallRowState.Removed;
            rows[2].State = UninstallRowState.NeedsRestart;
            var progress = new UninstallProgressViewModel(owner, rows);

            var window = new UninstallProgressWindow(progress);
            var content = (FrameworkElement)window.Content;
            var width = narrow ? (int)window.MinWidth : (int)window.Width;
            var height = narrow ? (int)window.MinHeight : (int)window.Height;
            result = WpfHarness.RenderWindow(window, $"uninstall-progress-restart-{theme}{(narrow ? "-narrow" : string.Empty)}", width, height);

            foreach (var name in new[] { "NeedsRestartLine", "RestartPanel", "RestartWarnLine", "RestartNowButton", "RestartLaterButton", "ButtonRow" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
                var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
                Assert.True(origin.Y + element.ActualHeight <= content.ActualHeight + 0.5, $"{name} leaves the window vertically");
            }

            // A deliberate click: neither button is the window's default or cancel button.
            var restartNow = FindByName<Wpf.Ui.Controls.Button>(content, "RestartNowButton")!;
            Assert.False(restartNow.IsDefault);

            progress.RestartLaterCommand.Execute(null);
            content.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, FindByName<FrameworkElement>(content, "RestartPanel")!.Visibility);
            Assert.Equal(Visibility.Visible, FindByName<FrameworkElement>(content, "NeedsRestartLine")!.Visibility);

            progress.Dispose();
        });

        AssertRendered(result);
    }

    /// <summary>
    /// Step 2 of the progress window: the leftovers per program with a long path, a registry key, an unticked item and a
    /// lower-bound size, the total, the select buttons and the two action buttons. The checkboxes must sit inside their
    /// cell and inside the list's rounded clip; the test fails when none was rendered.
    /// </summary>
    [Theory]
    [InlineData("de", "dark", false)]
    [InlineData("de", "light", true)]
    [InlineData("en", "dark", true)]
    [InlineData("en", "light", false)]
    public void Uninstall_progress_window_leftover_step_shows_reasons_and_the_explorer_button(string language, string theme, bool narrow)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var owner = CreateUninstallerViewModel();
            var rows = owner.AllRows.Where(row => row.Selectable && !row.IsRisky).Take(2).ToList();
            rows[0].State = UninstallRowState.Removed;
            rows[1].State = UninstallRowState.Removed;
            owner.RunFinished = true;
            owner.LeftoversRemoved = 2;
            owner.LeftoversFreedBytes = 3L * 1024 * 1024;
            owner.LeftoversRestorable = true;
            owner.LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(rows[0].Entry,
            [
                new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                    @"C:\Users\someone\AppData\Roaming\Mozilla\Firefox\Profiles\a-very-long-profile-folder-name.default-release\storage\permanent", "profile", true, 48L * 1024 * 1024, true, LeftoverReason.InstallFolder), true, null) { Opener = _ => { } },
                new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.RegistryKey, LeftoverLane.User,
                    @"HKCU\Software\Mozilla\Firefox", "Firefox", false, 0, Reason: LeftoverReason.PublisherAndNameKey), false, null) { Opener = _ => { } },
            ]));
            owner.LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(rows[1].Entry,
            [
                new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Shortcut, LeftoverLane.Machine,
                    @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Another Program.lnk", "Another", true, 2048, Reason: LeftoverReason.ShortcutIntoInstallFolder), true, null) { Opener = _ => { } },
                new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                    @"C:\Users\someone\AppData\Local\Another Program Cache", "Another", false, 4096, Reason: LeftoverReason.NameOnly), false, null) { Opener = _ => { } },
            ]));
            owner.UpdateLeftoverState();
            var progress = new UninstallProgressViewModel(owner, rows);

            var window = new UninstallProgressWindow(progress);
            var content = (FrameworkElement)window.Content;
            var width = narrow ? (int)window.MinWidth : (int)window.Width;
            var height = narrow ? (int)window.MinHeight : (int)window.Height;
            result = WpfHarness.RenderWindow(window, $"uninstall-progress-leftovers-{theme}-{language}{(narrow ? "-narrow" : string.Empty)}", width, height);

            Assert.True(AssertCheckBoxesUnclipped(content) >= 1, "no leftover checkbox was rendered, so nothing was measured");

            var reasons = FindAllByName<FrameworkElement>(content, "LeftoverReasonLine");
            Assert.Equal(4, reasons.Count);
            Assert.All(reasons, line => Assert.True(line.ActualWidth > 0 && line.ActualHeight > 0, "a reason line was not laid out"));
            var opens = FindAllByName<FrameworkElement>(content, "LeftoverOpenButton");
            Assert.Equal(3, opens.Count(button => button.ActualWidth > 0));
            Assert.All(opens.Where(button => button.ActualWidth > 0), button =>
            {
                var origin = button.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + button.ActualWidth <= content.ActualWidth + 0.5, "the Explorer button leaves the window");
            });
            foreach (var name in new[] { "HeaderLine", "LeftoversCard", "LeftoversHeading", "LeftoversFreesLine", "LeftoversAllButton", "LeftoversNoneButton",
                "LeftoversFreedLine", "RestorableLine", "ButtonRow", "RemoveLeftoversButton", "KeepLeftoversButton" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
                var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
                Assert.True(origin.Y + element.ActualHeight <= content.ActualHeight + 0.5, $"{name} leaves the window vertically");
            }

            Assert.NotEqual(Visibility.Visible, FindByName<FrameworkElement>(content, "ListCard")!.Visibility);
            progress.Dispose();
        });

        AssertRendered(result);
    }

    /// <summary>
    /// Step 2 of the progress window with residue: a removed program that still has a service, a scheduled task and an
    /// autostart entry lists them under its leftovers, display only, with a button into the startup window. Every part must
    /// be laid out and stay inside the window.
    /// </summary>
    [Theory]
    [InlineData("de", "dark", false)]
    [InlineData("de", "light", true)]
    [InlineData("en", "dark", true)]
    [InlineData("en", "light", false)]
    public void Uninstall_progress_window_lists_residue_next_to_the_leftovers(string language, string theme, bool narrow)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var owner = CreateUninstallerViewModel();
            var rows = owner.AllRows.Where(row => row.Selectable && !row.IsRisky).Take(1).ToList();
            rows[0].State = UninstallRowState.Removed;
            owner.RunFinished = true;
            owner.LeftoversRemoved = 0;
            owner.LeftoversRestorable = true;
            var group = new UninstallLeftoverGroupViewModel(rows[0].Entry,
            [
                new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                    @"C:\Users\someone\AppData\Local\Another Program Cache", "Another", true, 4096, Reason: LeftoverReason.NameOnly), true, null) { Opener = _ => { } },
            ]);
            var entry = rows[0].Entry;
            group.Residue.Add(new UninstallResidueRowViewModel(new UninstallResidue(entry, UninstallResidueKind.Service, "AnotherUpdateService",
                @"C:\Program Files\Another Program With A Very Long Folder Name\Updater\another-update-service-host.exe", true), (_, _) => { }));
            group.Residue.Add(new UninstallResidueRowViewModel(new UninstallResidue(entry, UninstallResidueKind.Task, "AnotherProgramNightlyCheck",
                @"C:\Program Files\Another Program With A Very Long Folder Name\check.exe", false), (_, _) => { }));
            group.Residue.Add(new UninstallResidueRowViewModel(new UninstallResidue(entry, UninstallResidueKind.Autostart, "AnotherTray",
                @"C:\Program Files\Another Program With A Very Long Folder Name\tray.exe", true), (_, _) => { }));
            owner.LeftoverGroups.Add(group);
            owner.UpdateLeftoverState();
            var progress = new UninstallProgressViewModel(owner, rows);

            var window = new UninstallProgressWindow(progress);
            var content = (FrameworkElement)window.Content;
            var width = narrow ? (int)window.MinWidth : (int)window.Width;
            var height = narrow ? (int)window.MinHeight : (int)window.Height;
            result = WpfHarness.RenderWindow(window, $"uninstall-progress-residue-{theme}-{language}{(narrow ? "-narrow" : string.Empty)}", width, height);

            foreach (var name in new[] { "ResidueTitle", "ResidueHint" })
                AssertInside(content, FindByName<FrameworkElement>(content, name), name);
            foreach (var name in new[] { "ResidueKindLine", "ResidueNameLine", "ResidueStateLine", "ResiduePathLine" })
            {
                var lines = FindAllByName<FrameworkElement>(content, name);
                Assert.Equal(3, lines.Count);
                Assert.All(lines, line => AssertInside(content, line, name));
            }
            var opens = FindAllByName<FrameworkElement>(content, "ResidueOpenButton");
            Assert.Equal(3, opens.Count);
            Assert.All(opens, button => AssertInside(content, button, "ResidueOpenButton"));
            progress.Dispose();
        });

        AssertRendered(result);
    }

    private static void AssertInside(FrameworkElement content, FrameworkElement? element, string name)
    {
        Assert.NotNull(element);
        Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
        var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
        Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
    }

    /// <summary>The leftover search in the progress window: running (spinner, elapsed time), with found folders and found nothing.</summary>
    [Theory]
    [InlineData("de", "dark", false, "running")]
    [InlineData("de", "light", true, "found")]
    [InlineData("en", "dark", true, "empty")]
    [InlineData("en", "light", false, "found")]
    public void Uninstall_progress_window_shows_the_leftover_search(string language, string theme, bool narrow, string phase)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var owner = CreateUninstallerViewModel();
            owner.IsLeftoverSearch = true;
            owner.IsScanningLeftovers = phase == "running";
            if (phase == "found")
            {
                var entry = new InstalledProgramEntry { Key = "leftover-search", Name = "Folders of programs no longer installed" };
                owner.LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(entry,
                [
                    new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                        @"C:\Users\someone\AppData\Roaming\A-Program-With-A-Rather-Long-Folder-Name\cache\temporary", "A-Program-With-A-Rather-Long-Folder-Name", false, 420L * 1024 * 1024), false, null),
                    new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                        @"C:\Users\someone\AppData\Local\OldTool", "OldTool", false, 12L * 1024 * 1024), false, null),
                ]));
            }

            owner.UpdateLeftoverState();
            var progress = new UninstallProgressViewModel(owner, []);

            var window = new UninstallProgressWindow(progress);
            var content = (FrameworkElement)window.Content;
            var width = narrow ? (int)window.MinWidth : (int)window.Width;
            var height = narrow ? (int)window.MinHeight : (int)window.Height;
            result = WpfHarness.RenderWindow(window, $"uninstall-progress-search-{phase}-{theme}-{language}{(narrow ? "-narrow" : string.Empty)}", width, height);

            Assert.Equal(Visibility.Visible, FindByName<FrameworkElement>(content, "LeftoversCard")!.Visibility);
            Assert.NotEqual(Visibility.Visible, FindByName<FrameworkElement>(content, "ListCard")!.Visibility);
            Assert.Equal(phase == "running", FindByName<FrameworkElement>(content, "ElapsedLine")!.Visibility == Visibility.Visible);
            Assert.Equal(phase == "empty", FindByName<FrameworkElement>(content, "LeftoversEmptyLine")!.Visibility == Visibility.Visible);
            if (phase == "found")
                Assert.True(AssertCheckBoxesUnclipped(content) >= 1, "no leftover checkbox was rendered, so nothing was measured");

            foreach (var name in new[] { "LeftoversCard", "LeftoversHeading" })
            {
                var element = FindByName<FrameworkElement>(content, name)!;
                var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
            }

            progress.Dispose();
        });

        AssertRendered(result);
    }

    private static UninstallRowViewModel UninstallConfirmRow(string name, CleanupRiskLevel level, UninstallRiskReason reason, long? size, bool interactive = false)
    {
        var listing = UninstallerViewModelTests.Listing(name, level, reason, size: size);
        if (interactive)
            listing = listing with { Plan = new UninstallPlan { Method = UninstallMethod.Interactive, Executable = @"C:\Program Files\X\setup.exe", Elevated = true } };

        return new UninstallRowViewModel(listing);
    }
}
