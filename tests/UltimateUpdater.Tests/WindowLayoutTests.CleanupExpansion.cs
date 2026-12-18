using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// A section that is closed does not build its rows, whatever opened or closed it: the list keeps opening fast with the
    /// expand-all command in reach. Expanding all then builds them, collapsing all takes the section bodies out of the layout again.
    /// </summary>
    [Fact]
    public void Cleanup_collapsed_group_does_not_realise_its_rows_until_expanded()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);
            foreach (var item in viewModel.Items)
                item.IsScanning = false;

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "cleanup-groups-collapsed", (int)window.MinWidth, 700, expandGroups: false);

            Assert.All(viewModel.Groups, g => Assert.False(g.IsExpanded));
            var built = CleanupSubsetRescanTests.Descendants<FrameworkElement>(content)
                .Where(e => e.DataContext is CleanupItemViewModel).ToList();
            Assert.True(built.Count == 0, $"{built.Count} row elements built while every group is closed, first: {built.FirstOrDefault()?.GetType().Name} {built.FirstOrDefault()?.Name}");

            viewModel.ExpandAllCommand.Execute(null);
            content.UpdateLayout();

            Assert.NotEmpty(CleanupSubsetRescanTests.Descendants<FrameworkElement>(content)
                .Where(e => e.DataContext is CleanupItemViewModel && e.ActualHeight > 0));

            viewModel.CollapseAllCommand.Execute(null);
            content.UpdateLayout();

            Assert.DoesNotContain(
                CleanupSubsetRescanTests.Descendants<FrameworkElement>(content).Where(e => e.DataContext is CleanupItemViewModel),
                IsShown);
        });
    }

    /// <summary>True while no element from here up to the root is collapsed or hidden.</summary>
    private static bool IsShown(DependencyObject element)
    {
        for (var node = element; node is not null; node = System.Windows.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
                return false;
        }

        return true;
    }

    /// <summary>The one toggle button reaches the view model's command, its label and tooltip flip with the state, a click opens every section, and the two shortcuts stay.</summary>
    [Fact]
    public void Cleanup_toggle_button_flips_its_label_and_expands_every_group()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "cleanup-expand-buttons", (int)window.MinWidth, 700, expandGroups: false);
            content.DataContext = viewModel;

            Assert.Null(FindByName<FrameworkElement>(content, "CleanupExpandAllButton"));
            Assert.Null(FindByName<FrameworkElement>(content, "CleanupCollapseAllButton"));

            var toggle = FindByName<Wpf.Ui.Controls.Button>(content, "CleanupToggleAllButton")!;
            var toggleText = FindByName<System.Windows.Controls.TextBlock>(content, "CleanupToggleAllText")!;
            var toggleIcon = FindByName<Wpf.Ui.Controls.SymbolIcon>(content, "CleanupToggleAllIcon")!;
            Assert.Same(viewModel.ToggleAllGroupsCommand, toggle.Command);
            Assert.True(viewModel.AnyGroupCollapsed);
            Assert.Equal("Alle aufklappen", toggleText.Text);
            Assert.Equal("Alle aufklappen (Strg+Plus)", toggle.ToolTip);
            Assert.Equal(Wpf.Ui.Controls.SymbolRegular.ArrowMaximizeVertical24, toggleIcon.Symbol);

            viewModel.ToggleAllGroupsCommand.Execute(null);
            content.UpdateLayout();
            Assert.False(viewModel.AnyGroupCollapsed);
            Assert.All(viewModel.Groups.Where(g => g.IsVisibleUnderFilter && g.Items.Any(i => i.Target.DefaultVisible)), g => Assert.True(g.IsExpanded));
            Assert.Equal("Alle zuklappen", toggleText.Text);
            Assert.Equal("Alle zuklappen (Strg+Minus)", toggle.ToolTip);
            Assert.Equal(Wpf.Ui.Controls.SymbolRegular.ArrowMinimizeVertical24, toggleIcon.Symbol);

            // Closing one section brings the expand label back; a second click opens it again.
            viewModel.Groups.First(g => g.IsExpanded).IsExpanded = false;
            Assert.True(viewModel.AnyGroupCollapsed);
            Assert.Equal("Alle aufklappen", toggleText.Text);
            viewModel.ToggleAllGroupsCommand.Execute(null);
            Assert.False(viewModel.AnyGroupCollapsed);
            Assert.Equal("Alle zuklappen", toggleText.Text);

            var bindings = window.InputBindings.OfType<System.Windows.Input.KeyBinding>().ToList();
            Assert.Contains(bindings, b => b.Key == System.Windows.Input.Key.OemPlus && b.Modifiers == System.Windows.Input.ModifierKeys.Control);
            Assert.Contains(bindings, b => b.Key == System.Windows.Input.Key.OemMinus && b.Modifiers == System.Windows.Input.ModifierKeys.Control);
        });
    }
}
