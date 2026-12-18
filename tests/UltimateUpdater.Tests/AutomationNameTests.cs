using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Cleanup.LargeItems;
using UltimateUpdater.Services.Help;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Automation;
using UltimateUpdater.ViewModels.Startup;
using UltimateUpdater.ViewModels.Uninstall;
using UltimateUpdater.Views.Automation;
using UltimateUpdater.Views.Startup;
using UltimateUpdater.Views.Uninstall;
using Xunit;

namespace UltimateUpdater.Tests;

/// <summary>
/// What a screen reader announces for a control is the name of its UI Automation peer, not the text a sighted
/// user sees next to it. Every window the app owns is built offscreen (never shown), its visual tree is walked,
/// and each button, combo box, text box, slider and list must have a peer with a non-empty name.
/// A control that is neither focusable nor a tab stop is decoration and exempt.
/// </summary>
[Collection(WpfRenderCollection.Name)]
[Trait("Layer", "UI")]
public class AutomationNameTests
{
    [Fact]
    public void Every_interactive_control_in_every_window_has_an_automation_name()
    {
        var violations = new List<string>();
        var windows = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            ((App)Application.Current).StyleTitleBarButtons();
            foreach (var (name, window) in BuildWindows())
            {
                windows++;
                Walk(name, Arrange(window), violations, ancestorCollapsed: false);
            }
        });

        Assert.True(windows >= 27, $"only {windows} windows were built");
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations.Distinct()));
    }

    /// <summary>
    /// A list whose items are view models is announced item by item: the item peer (a DataItem) and its container
    /// take their name from the container's automation name and fall back to the item's type name, which a screen
    /// reader would read out as "UltimateUpdater.ViewModels...". Every realized item of every list must be named
    /// by what the user sees, never by its type.
    /// </summary>
    [Fact]
    public void No_list_item_in_any_window_is_announced_by_its_type_name()
    {
        var violations = new List<string>();
        var lists = 0;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            ((App)Application.Current).StyleTitleBarButtons();
            foreach (var (name, window) in BuildWindows())
                lists += WalkLists(name, Arrange(window), violations, ancestorCollapsed: false);
        });

        Assert.True(lists >= 20, $"only {lists} lists were inspected");
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations.Distinct()));
    }

    /// <summary>Positive control for the list walk: a view model without a name binding is reported, a named one is not.</summary>
    [Fact]
    public void The_list_walk_reports_an_item_named_by_its_type_and_accepts_a_named_one()
    {
        var violations = new List<string>();

        WpfHarness.OnUiThread(() =>
        {
            var bare = new ListBox { ItemsSource = new[] { new NamelessRow() } };
            var named = new ListBox { ItemsSource = new[] { new NamelessRow() } };
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(NamelessRow.Title))));
            named.ItemContainerStyle = style;
            var host = new StackPanel { Children = { bare, named } };
            host.Measure(new Size(300, 300));
            host.Arrange(new Rect(0, 0, 300, 300));
            host.UpdateLayout();

            Assert.Equal(1, WalkLists("bare", bare, violations, ancestorCollapsed: false));
            Assert.NotEmpty(violations);
            violations.Clear();
            WalkLists("named", named, violations, ancestorCollapsed: false);
            Assert.Empty(violations);
        });
    }

    private sealed class NamelessRow
    {
        public string Title => "Row title";
    }

    private static int WalkLists(string windowName, DependencyObject node, List<string> violations, bool ancestorCollapsed)
    {
        var collapsed = ancestorCollapsed || node is UIElement { Visibility: Visibility.Collapsed };
        var count = 0;

        if (!collapsed && node is ItemsControl list && list.HasItems)
        {
            count++;
            var listPeer = UIElementAutomationPeer.CreatePeerForElement(list);
            var itemPeers = (listPeer?.GetChildren() ?? []).OfType<ItemAutomationPeer>().ToList();
            for (var i = 0; i < list.Items.Count; i++)
            {
                var item = list.Items[i];
                if (item is null or string or DependencyObject)
                    continue;

                var names = new List<(string Kind, string? Name)>();
                if (list.ItemContainerGenerator.ContainerFromIndex(i) is UIElement container)
                    names.Add(("container", UIElementAutomationPeer.CreatePeerForElement(container)?.GetName()));
                foreach (var itemPeer in itemPeers.Where(peer => ReferenceEquals(peer.Item, item)))
                    names.Add(("item peer", itemPeer.GetName()));

                foreach (var (kind, name) in names)
                    if (IsTypeName(name, item))
                        violations.Add($"{windowName}: {Describe(list)} {kind} of {item.GetType().Name} is announced as '{name}'");
            }
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            count += WalkLists(windowName, VisualTreeHelper.GetChild(node, i), violations, collapsed);
        return count;
    }

    private static bool IsTypeName(string? name, object item)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var type = item.GetType();
        return name.Contains("ViewModel", StringComparison.Ordinal)
            || name == type.FullName
            || name == type.Name
            || name.StartsWith(type.Name + " {", StringComparison.Ordinal);
    }

    /// <summary>Positive control: without it a green walk could only mean the walk saw nothing.</summary>
    [Fact]
    public void The_walk_reports_a_text_box_without_a_name_and_accepts_a_named_one()
    {
        var violations = new List<string>();

        WpfHarness.OnUiThread(() =>
        {
            var unnamed = new TextBox();
            var named = new TextBox();
            AutomationProperties.SetName(named, "Search");
            var host = new StackPanel { Children = { unnamed, named } };
            host.Measure(new Size(200, 200));
            host.Arrange(new Rect(0, 0, 200, 200));

            Walk("control", host, violations, ancestorCollapsed: false);
        });

        Assert.Single(violations);
    }

    private static void Walk(string windowName, DependencyObject node, List<string> violations, bool ancestorCollapsed)
    {
        var collapsed = ancestorCollapsed || node is UIElement { Visibility: Visibility.Collapsed };

        if (!collapsed && node is UIElement element && NeedsName(element) && !HasName(element))
            violations.Add($"{windowName}: {Describe(element)} has no automation name");

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            Walk(windowName, VisualTreeHelper.GetChild(node, i), violations, collapsed);
    }

    private static bool NeedsName(UIElement element)
    {
        if (element is not (ButtonBase or ComboBox or TextBox or Slider or ListBox or TabControl))
            return false;

        // Decoration: cannot be reached by keyboard or screen reader focus, so nobody lands on it unnamed.
        if (!element.Focusable && !(element is Control { IsTabStop: true }))
            return false;

        // Parts of a stock control's own template (drop-down toggle, edit box, scroll and slider buttons):
        // the control they belong to is the one a screen reader announces, and it is checked itself. An Expander's
        // header toggle is not exempt: the template must hand the Expander's name on to it.
        return element is not FrameworkElement { TemplatedParent: ComboBox or Slider or ScrollBar or ScrollViewer or TabControl or Calendar };
    }

    private static bool HasName(UIElement element)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(element);
        return peer is not null && !string.IsNullOrWhiteSpace(peer.GetName());
    }

    private static string Describe(UIElement element)
    {
        var parts = new List<string>();
        DependencyObject? node = element;
        while (node is not null && parts.Count < 6)
        {
            parts.Add(node is FrameworkElement { Name.Length: > 0 } named ? $"{node.GetType().Name} '{named.Name}'" : node.GetType().Name);
            node = VisualTreeHelper.GetParent(node);
        }

        var context = (element as FrameworkElement)?.DataContext?.GetType().Name;
        return string.Join(" < ", parts) + (context is null ? string.Empty : $" (data: {context})");
    }

    /// <summary>
    /// Lays the window's content out where it is, never shown: bindings that look for the owning Window (the
    /// cleanup rows bind their command and label through it) only resolve while the content stays attached.
    /// The content is measured itself: a window that was never shown reports itself collapsed and measures to
    /// nothing, so laying out the Window would leave an empty visual tree for the walk.
    /// </summary>
    internal static FrameworkElement Arrange(Window window)
    {
        var root = (FrameworkElement)window.Content;
        var width = double.IsNaN(window.Width) ? 900 : Math.Max(window.Width, 600);
        var height = double.IsNaN(window.Height) ? 1400 : Math.Max(window.Height, 900);
        for (var pass = 0; pass < 2; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
        }

        // Names a window sets once its title bar has loaded (the help button) are applied by queued work.
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        return root;
    }

    private sealed class StartupFixture : StartupViewModelFixture
    {
        public StartupViewModel Create(StartupTab tab)
        {
            _inventory.Apps.AddRange([App("Discord"), App("Defender notifier", system: true), App("Windows Security", system: true, locked: true)]);
            _inventory.Services.Add(Service("Spooler"));
            _inventory.Tasks.Add(NewTask("Update Task", @"\"));
            var model = Model();
            model.HideSystemEntries = false;
            model.OpenAsync().GetAwaiter().GetResult();
            model.ActiveSection = model.Sections.Single(section => section.Kind == tab);
            if (tab != StartupTab.Apps)
                model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            return model;
        }
    }

    internal static IEnumerable<(string Name, Window Window)> BuildWindows()
    {
        foreach (var built in AccessibilityWalkTests.BuildWindows())
            yield return built;

        LocalizationService.Instance.Apply("en");
        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));

        yield return ("PowerActionCountdownWindow", new PowerActionCountdownWindow(
            new PowerActionCountdownViewModel(PowerAction.Restart, "Git", TimeProvider.System)));
        yield return ("WhatsNewWindow", new WhatsNewWindow(new WhatsNewViewModel(new Version(1, 1, 2), new Version(1, 2, 0), logging)));
        yield return ("HelpWindow", new HelpWindow(new HelpViewModel(HelpTopic.Main, logging)));
        yield return ("HelpWindow.Uninstaller", new HelpWindow(new HelpViewModel(HelpTopic.Uninstaller, logging)));
        yield return ("DiagnosticsPreviewWindow", new DiagnosticsPreviewWindow(new DiagnosticsPreviewViewModel(
            [new DiagnosticsPart(DiagnosticsBundle.SystemFileName, "App version: 1.0.0")], logging)));

        var largeItems = new LargeItemsViewModel(logging, [new LargeItemsDriveViewModel(@"D:\", 100L * 1024 * 1024 * 1024) { IsSelected = true }]);
        largeItems.ShowReport(new LargeItemReport(
            [new LargeItem(@"D:\Games\Setup.iso", 512L * 1024 * 1024, new DateTime(2024, 11, 30), false)],
            [new LargeItem(@"D:\Archive", 21L * 1024 * 1024 * 1024, new DateTime(2025, 3, 14), false)],
            0));
        yield return ("LargeItemsWindow", new LargeItemsWindow(largeItems));

        yield return ("CleanupProfileNameDialog", new CleanupProfileNameDialog(string.Empty));

        var store = new CustomCleanupTaskStore(settings, logging, new AnyFolderPathProbe());
        var editor = new CustomCleanupTaskEditorViewModel(
            null, store, new AnyFolderPathProbe(), (_, _) => Task.FromResult(new CustomTaskRunResult(12, 48L * 1024 * 1024, 0, 0, null)), TimeSpan.Zero)
        {
            Name = "Archive scans",
            Folder = @"C:\Windows\System32",
            UseName = true,
            NamePatterns = "*.pdf;*.tmp",
            Action = CustomTaskAction.Move,
            Destination = @"D:\Archive",
            Zip = CustomTaskZipMode.OneArchive,
            RunElevated = true,
        };
        Task.Run(() => editor.ValidateAsync()).GetAwaiter().GetResult();
        yield return ("CustomCleanupTaskWindow", new CustomCleanupTaskWindow(editor));

        var uninstaller = UninstallerViewModelTests.LoadedAsync(
            UninstallerViewModelTests.Listing("Mozilla Firefox", size: 280L * 1024 * 1024, installed: new DateOnly(2026, 3, 2), publisher: "Mozilla"),
            UninstallerViewModelTests.Listing("Chipset Device Software", CleanupRiskLevel.Risky, UninstallRiskReason.Hardware, size: 12L * 1024 * 1024),
            UninstallerViewModelTests.Listing("Git.Git", kind: UninstallEntryKind.Package, size: 330L * 1024 * 1024),
            UninstallerViewModelTests.Listing("Apex Legends", CleanupRiskLevel.Safe, UninstallRiskReason.Game, size: 61L * 1024 * 1024 * 1024)).GetAwaiter().GetResult().ViewModel;
        uninstaller.HideUnavailable = false;
        uninstaller.ShowSystemEntries = true;
        yield return ("UninstallerWindow", new UninstallerWindow(uninstaller));

        var rows = uninstaller.AllRows.Where(row => row.Selectable).Take(3).ToList();
        yield return ("UninstallConfirmWindow", new UninstallConfirmWindow(new UninstallConfirmViewModel(rows, restorePointWanted: true)));

        rows[0].State = UninstallRowState.Removed;
        rows[1].State = UninstallRowState.Failed;
        rows[1].Reason = "The program reported error code 1603.";
        rows[1].ResultDetail = "Error 1603: a fatal error occurred during installation.";
        rows[2].State = UninstallRowState.Waiting;
        yield return ("UninstallProgressWindow", new UninstallProgressWindow(new UninstallProgressViewModel(uninstaller, rows)));

        using var startup = new StartupFixture();
        foreach (var tab in new[] { StartupTab.Apps, StartupTab.Services, StartupTab.Tasks })
            yield return ($"StartupWindow.{tab}", new StartupWindow(startup.Create(tab)));

        yield return ("StartupShortcutDialog", new StartupShortcutDialog(
            new StartupShortcutDialogViewModel(StartupShortcutMode.Add, "My tool", @"C:\Missing\folder\tool.exe", "--minimized")));

        PromptLine[] lines = [new("Git", "2.53.0 to 2.54.0", false), new("7-Zip", "23.01 to 24.05", true)];
        yield return ("AutomationPromptWindow.Updates", new AutomationPromptWindow(AutomationPromptViewModel.ForUpdates(lines, TimeProvider.System)));
        yield return ("AutomationPromptWindow.Cleanup", new AutomationPromptWindow(
            AutomationPromptViewModel.ForCleanup("Weekly", "5.4 GB", lines, TimeProvider.System)));
    }
}
