using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UltimateUpdater.ViewModels.Uninstall;
using UltimateUpdater.Views.Uninstall;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>A real left press on <paramref name="element"/>: the mouse-down event the framework turns into the preview left-button event.</summary>
    private static void PressLeft(UIElement element) =>
        element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Mouse.PreviewMouseDownEvent,
            Source = element,
        });

    /// <summary>What a real click at the middle of <paramref name="element"/> would hit first.</summary>
    private static UIElement HitAtCentre(FrameworkElement content, FrameworkElement element)
    {
        var point = element.TransformToAncestor(content).Transform(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        var hit = VisualTreeHelper.HitTest(content, point)?.VisualHit;
        Assert.NotNull(hit);
        while (hit is not null and not UIElement)
            hit = VisualTreeHelper.GetParent(hit);

        return (UIElement)hit!;
    }

    /// <summary>A click on a selectable row ticks it, wherever on the row it lands (the box, the name, the empty space); a row that cannot be removed stays unticked and says why.</summary>
    [Fact]
    public void Uninstaller_a_click_on_the_box_or_the_row_toggles_the_tick()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            ApplyTheme("dark");

            var viewModel = CreateUninstallerViewModel();
            var window = new UninstallerWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "uninstaller-click-en", (int)window.Width, (int)window.Height);

            var items = VisualDescendants<ListBoxItem>(content).ToList();
            ListBoxItem ItemOf(string name) =>
                items.FirstOrDefault(item => item.DataContext is UninstallRowViewModel row && row.Name == name)
                ?? throw new InvalidOperationException($"no container for '{name}'; contexts: {string.Join(" | ", items.Select(item => item.DataContext?.GetType().Name))}");

            var firefox = ItemOf("Mozilla Firefox (x64 de)");
            var row = (UninstallRowViewModel)firefox.DataContext;
            var box = VisualDescendants<CheckBox>(firefox).Single();
            Assert.False(box.IsHitTestVisible, "the box must not swallow the click the row handles");

            // The click on the box lands on whatever is under it.
            PressLeft(HitAtCentre(content, box));
            Assert.True(row.IsSelected);
            Assert.True(box.IsChecked);

            PressLeft(HitAtCentre(content, box));
            Assert.False(row.IsSelected);

            // On the name, and on the empty space of the row.
            PressLeft(VisualDescendants<TextBlock>(firefox).First(text => text.Text == row.Name));
            Assert.True(row.IsSelected);
            PressLeft(VisualDescendants<Grid>(firefox).First());
            Assert.False(row.IsSelected);

            // A row that cannot be removed ignores the click and explains itself.
            var own = ItemOf("Uninstall Itself");
            var ownRow = (UninstallRowViewModel)own.DataContext;
            PressLeft(VisualDescendants<Grid>(own).First());
            Assert.False(ownRow.IsSelected);
            Assert.Equal(ownRow.UnavailableReason, VisualDescendants<Grid>(own).First().ToolTip);
            Assert.NotEmpty(ownRow.UnavailableReason);
            Assert.Equal(row.MethodText, VisualDescendants<Grid>(firefox).First().ToolTip);

            // The reason is also written on the row itself, not only in the tooltip.
            var reasonLine = VisualDescendants<TextBlock>(own).FirstOrDefault(text => text.Text == ownRow.UnavailableReason);
            Assert.NotNull(reasonLine);
            Assert.True(reasonLine!.Visibility == Visibility.Visible && reasonLine.ActualHeight > 0, "the reason line of a locked row is not shown");
        });
    }

    /// <summary>
    /// The 20 px box of the header and of every row is drawn whole: the check box template's default padding (11 px a
    /// side) once squeezed it into a 36 px column, which cut the box to 14 px.
    /// </summary>
    [Fact]
    public void Uninstaller_the_check_boxes_are_not_cut()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");
            ApplyTheme("dark");

            var window = new UninstallerWindow(CreateUninstallerViewModel());
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "uninstaller-boxes-de", (int)window.MinWidth, (int)window.MinHeight);

            var boxes = VisualDescendants<CheckBox>(content)
                .Where(box => box.Name == "HeaderCheck" || box.DataContext is UninstallRowViewModel)
                .Where(box => box.Visibility == Visibility.Visible)
                .ToList();
            Assert.True(boxes.Count >= 2, $"only {boxes.Count} boxes found");
            foreach (var box in boxes)
            {
                var glyph = VisualDescendants<System.Windows.Controls.Primitives.BulletDecorator>(box).Single();
                Assert.True(glyph.ActualWidth >= 20, $"the box of '{AutomationProperties.GetName(box)}' is only {glyph.ActualWidth} px wide");
            }
        });
    }

    /// <summary>The header box ticks every safe row of the tab on show and clears them on the next click; its state follows hand ticks.</summary>
    [Fact]
    public void Uninstaller_the_header_box_ticks_the_shown_tab()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            ApplyTheme("dark");

            var viewModel = CreateUninstallerViewModel();
            var window = new UninstallerWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "uninstaller-header-en", (int)window.Width, (int)window.Height);

            var header = FindByName<CheckBox>(content, "HeaderCheck");
            Assert.NotNull(header);
            Assert.True(header!.IsEnabled);
            Assert.Equal(false, header.IsChecked);

            header.IsChecked = true;   // what a click does to a TwoWay-bound box
            var programs = viewModel.ActiveSection.Rows;
            Assert.All(programs.Where(r => r.Selectable && !r.IsRisky), r => Assert.True(r.IsSelected));
            Assert.All(programs.Where(r => r.IsRisky || !r.Selectable), r => Assert.False(r.IsSelected));
            Assert.All(viewModel.AllRows.Where(r => !programs.Contains(r)), r => Assert.False(r.IsSelected));

            programs.First(r => r.IsSelected).IsSelected = false;
            Assert.Null(header.IsChecked);

            viewModel.HeaderCheckState = true;
            viewModel.HeaderCheckState = false;
            Assert.Equal(0, viewModel.SelectedCount);
            Assert.Equal(false, header.IsChecked);
        });
    }

    /// <summary>The table is one virtualizing list: with hundreds of rows only the visible ones get containers.</summary>
    [Fact]
    public void Uninstaller_the_table_virtualizes_its_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            ApplyTheme("dark");

            var listings = Enumerable.Range(0, 400)
                .Select(i => UninstallerViewModelTests.Listing($"Program {i:000}", size: (i + 1) * 1024L * 1024))
                .ToList();
            var viewModel = new UninstallerViewModel(new StaticUninstallerBackend(listings), new LoggingService());
            viewModel.LoadAsync().GetAwaiter().GetResult();
            var window = new UninstallerWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "uninstaller-many-en", (int)window.Width, (int)window.Height);

            var list = FindByName<ListBox>(content, "RowList");
            Assert.NotNull(list);
            Assert.Equal(400, list!.Items.Count);
            Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
            var containers = VisualDescendants<ListBoxItem>(content).Count();
            Assert.InRange(containers, 1, 60);
        });
    }
}
