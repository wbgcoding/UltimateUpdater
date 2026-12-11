using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Startup;
using UltimateUpdater.ViewModels.Startup;
using UltimateUpdater.Views.Startup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>A realistic inventory behind the Startup window: ordinary rows, long names, a Risky and a locked one, services and tasks.</summary>
    private sealed class StartupRenderFixture : StartupViewModelFixture
    {
        public StartupViewModel Create(StartupTab tab, bool showSystem, bool many = false)
        {
            _inventory.Apps.AddRange(
            [
                App("Discord") with { Publisher = "Discord Inc.", Impact = StartupImpact.High },
                App("Microsoft Teams with a long product name that has to be cut off before it reaches the next column") with { Publisher = "Microsoft Corporation", Impact = StartupImpact.Medium },
                App("Steam") with { Publisher = "Valve Corporation", Impact = StartupImpact.Low, Enabled = false },
                App("Defender notifier", system: true) with { Publisher = "Microsoft Corporation", Risk = CleanupRiskLevel.Risky, RiskReason = StartupRiskReason.Security },
                App("Old updater") with { TargetMissing = true, Risk = CleanupRiskLevel.Considered, RiskReason = StartupRiskReason.BrokenTarget },
                App("Windows Security", system: true, locked: true) with { Publisher = "Microsoft Corporation" },
            ]);
            _inventory.Services.AddRange(
            [
                Service("Spooler") with { Publisher = "Microsoft Corporation", IsRunning = true },
                Service("Fax", type: StartupServiceStartType.Manual) with { Publisher = "Microsoft Corporation" },
                Service("A third party update service with a long display name", type: StartupServiceStartType.AutomaticDelayed) with { Publisher = "Some Vendor" },
                Service("RpcSs", locked: true) with { Publisher = "Microsoft Corporation", IsRunning = true },
            ]);
            _inventory.Tasks.AddRange(
            [
                NewTask("Adobe Acrobat Update Task", @"\") with
                {
                    Publisher = "Adobe", Triggers = StartupTaskTriggers.Time, LastRun = new DateTime(2026, 12, 9, 8, 30, 0), NextRun = new DateTime(2026, 12, 10, 8, 30, 0),
                },
                NewTask("OneDrive Standalone Update Task", @"\") with { Triggers = StartupTaskTriggers.Logon, LastRun = new DateTime(2026, 12, 8, 7, 0, 0) },
                NewTask("Consolidator", @"\Microsoft\Windows\Customer Experience Improvement Program\") with { Triggers = StartupTaskTriggers.Boot, IsSystem = true },
            ]);
            _inventory.Unreadable = 3;
            if (many)
                AddManyApps();

            var model = Model();
            model.HideSystemEntries = !showSystem;
            model.OpenAsync().GetAwaiter().GetResult();
            model.ActiveSection = model.Sections.Single(section => section.Kind == tab);
            if (tab != StartupTab.Apps)
                model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            return model;
        }

        /// <summary>Tops the apps up to forty: red and yellow dots, locked, system (greyed while shown), broken, switched off and kept off.</summary>
        private void AddManyApps()
        {
            for (var i = 1; i <= 34; i++)
            {
                var entry = App($"Sample app {i:00}", system: i % 5 == 0, locked: i % 10 == 0) with
                {
                    Publisher = i % 6 == 0 ? null : "Example Publisher",
                    Enabled = i % 4 != 0,
                    Impact = (StartupImpact)(i % 5),
                    TargetMissing = i % 11 == 0,
                    Risk = i % 7 == 0 ? CleanupRiskLevel.Risky : i % 3 == 0 ? CleanupRiskLevel.Considered : CleanupRiskLevel.Safe,
                    RiskReason = i % 7 == 0 ? StartupRiskReason.Security : i % 3 == 0 ? StartupRiskReason.MachineScope : StartupRiskReason.None,
                };
                _inventory.Apps.Add(entry);
                if (i % 8 == 0)
                    StartupGuard.TryPin(_settings.Current.StartupManager, entry, DateTimeOffset.Now);
            }
        }
    }

    private static void AssertStartupLaidOut(FrameworkElement content)
    {
        foreach (var name in new[] { "SearchBox", "HideSystemCheck", "RefreshButton", "TableHeader", "RowList" })
        {
            var element = FindByName<FrameworkElement>(content, name);
            Assert.NotNull(element);
            Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
            var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
            Assert.True(origin.X >= 0 && origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the window horizontally");
            Assert.True(origin.Y >= 0 && origin.Y + element.ActualHeight <= content.ActualHeight + 0.5, $"{name} leaves the window vertically");
        }

        // The search box gets at least its own MinWidth: a crowded toolbar squeezed it until the placeholder was cut off.
        var search = FindByName<FrameworkElement>(content, "SearchBox")!;
        var column = ((Grid)search.Parent).ColumnDefinitions[Grid.GetColumn(search)].ActualWidth;
        Assert.True(column >= search.MinWidth - 0.5, $"SearchBox gets {column:0} of its {search.MinWidth:0} px");

        // The search, the filter and the buttons sit side by side without touching.
        var items = new[] { "SearchBox", "HideSystemCheck", "RefreshButton" }
            .Select(name => FindByName<FrameworkElement>(content, name)!)
            .Where(element => element.IsVisible)
            .Select(element => (Left: element.TransformToAncestor(content).Transform(new Point(0, 0)).X, Right: element.TransformToAncestor(content).Transform(new Point(0, 0)).X + element.ActualWidth))
            .OrderBy(item => item.Left)
            .ToList();
        for (var i = 1; i < items.Count; i++)
            Assert.True(items[i - 1].Right <= items[i].Left + 0.5, $"toolbar item {i} overlaps the one before it");

        // The column header cells and the row cells use the same widths, so a label sits over its values.
        var header = FindByName<Grid>(content, "TableHeader")!;
        Assert.True(header.ColumnDefinitions.Sum(definition => definition.ActualWidth) <= header.ActualWidth + 0.5, "the header columns are wider than the header");

        AssertRowCellsDoNotOverlap(content);
    }

    /// <summary>
    /// In every realised row no text cell reaches into the next one: a long name is trimmed inside its column
    /// (an Auto-sized name used to run under the publisher and status cells).
    /// </summary>
    private static void AssertRowCellsDoNotOverlap(FrameworkElement content)
    {
        var rows = FindAllByName<Grid>(content, "RowContent");
        Assert.NotEmpty(rows);

        foreach (var row in rows)
        {
            var cells = FindAllDescendants<TextBlock>(row)
                .Where(text => text.Text.Length > 0 && text.ActualWidth > 0)
                .Select(text =>
                {
                    var origin = text.TransformToAncestor(content).Transform(new Point(0, 0));
                    return (Text: text.Text, Rect: new Rect(origin.X, origin.Y, text.ActualWidth, text.ActualHeight));
                })
                .ToList();

            Assert.True(cells.Count >= 3, "a row shows its name, publisher and status");
            for (var i = 0; i < cells.Count; i++)
            {
                for (var j = i + 1; j < cells.Count; j++)
                {
                    var overlapX = Math.Min(cells[i].Rect.Right, cells[j].Rect.Right) - Math.Max(cells[i].Rect.Left, cells[j].Rect.Left);
                    var overlapY = Math.Min(cells[i].Rect.Bottom, cells[j].Rect.Bottom) - Math.Max(cells[i].Rect.Top, cells[j].Rect.Top);
                    Assert.False(overlapX > 0.5 && overlapY > 0.5, $"row cells overlap: '{cells[i].Text}' and '{cells[j].Text}'");
                }
            }
        }
    }

    [Theory]
    [InlineData("de", "dark", StartupTab.Apps)]
    [InlineData("de", "light", StartupTab.Services)]
    [InlineData("en", "dark", StartupTab.Tasks)]
    [InlineData("en", "light", StartupTab.Apps)]
    public void Startup_window_renders_every_tab(string language, string theme, StartupTab tab)
    {
        RenderResult? result = null;
        using var fixture = new StartupRenderFixture();

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var window = new StartupWindow(fixture.Create(tab, showSystem: true));
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"startup-{tab}-{theme}-{language}", (int)window.Width, (int)window.Height);
            AssertStartupLaidOut(content);

            var rows = FindByName<ListBox>(content, "RowList")!;
            Assert.True(rows.Items.Count > 0, "the list is empty");
            Assert.NotEqual(Visibility.Visible, FindByName<FrameworkElement>(content, "EmptyState")!.Visibility);
        });

        AssertRendered(result);
    }

    /// <summary>The window at its minimum width and height: the toolbar, the tabs and the column header still fit.</summary>
    [Theory]
    [InlineData("de", StartupTab.Tasks)]
    [InlineData("en", StartupTab.Apps)]
    public void Startup_window_at_its_minimum_size_renders(string language, StartupTab tab)
    {
        RenderResult? result = null;
        using var fixture = new StartupRenderFixture();

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("dark");

            var window = new StartupWindow(fixture.Create(tab, showSystem: false));
            Assert.Equal(960d, window.MinWidth);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"startup-narrow-{tab}-{language}", (int)window.MinWidth, (int)window.MinHeight);
            AssertStartupLaidOut(content);
        });

        AssertRendered(result);
    }

    /// <summary>A search without a match shows the empty text, not an empty list.</summary>
    [Fact]
    public void Startup_window_shows_the_empty_state_for_a_search_without_a_match()
    {
        using var fixture = new StartupRenderFixture();

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            ApplyTheme("dark");

            var viewModel = fixture.Create(StartupTab.Apps, showSystem: true);
            viewModel.SearchText = "zzz-no-such-entry";
            var window = new StartupWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "startup-empty-en", (int)window.Width, (int)window.Height);

            Assert.Equal(Visibility.Visible, FindByName<FrameworkElement>(content, "EmptyState")!.Visibility);
            Assert.Equal(0, FindByName<ListBox>(content, "RowList")!.Items.Count);
        });
    }

    /// <summary>The add, edit and rename dialog in both languages and themes: every field and the buttons fit, a missing file shows its hint.</summary>
    [Theory]
    [InlineData("en", "light", StartupShortcutMode.Add)]
    [InlineData("de", "dark", StartupShortcutMode.Add)]
    [InlineData("en", "dark", StartupShortcutMode.Edit)]
    [InlineData("de", "light", StartupShortcutMode.Rename)]
    public void Startup_shortcut_dialog_renders(string language, string theme, StartupShortcutMode mode)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var model = mode switch
            {
                StartupShortcutMode.Add => new StartupShortcutDialogViewModel(mode, "My tool", @"C:\Missing\folder\tool.exe", "--minimized"),
                StartupShortcutMode.Edit => new StartupShortcutDialogViewModel(mode, "Discord", @"C:\Windows\notepad.exe", "--start-minimized"),
                _ => new StartupShortcutDialogViewModel(mode, "Discord", string.Empty, string.Empty, ".lnk", "Discord.lnk"),
            };
            var window = new StartupShortcutDialog(model);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"startup-dialog-{mode}-{theme}-{language}", (int)window.Width, 340);

            foreach (var name in new[] { "NameBox", "SaveButton" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} was not laid out");
                var origin = element.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X + element.ActualWidth <= content.ActualWidth + 0.5, $"{name} leaves the dialog");
            }

            var target = FindByName<FrameworkElement>(content, "TargetBox");
            var targetGroup = (FrameworkElement)((FrameworkElement)target!.Parent).Parent;
            Assert.Equal(mode != StartupShortcutMode.Rename, targetGroup.Visibility == Visibility.Visible);
        });

        AssertRendered(result);
    }
}
