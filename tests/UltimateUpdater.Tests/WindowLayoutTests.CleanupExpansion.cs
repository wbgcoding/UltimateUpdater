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

    /// <summary>Both toolbar buttons and the two shortcuts reach the commands of the window's view model, and the tooltips name the shortcuts.</summary>
    [Fact]
    public void Cleanup_expand_and_collapse_buttons_and_shortcuts_are_bound()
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

            var expand = FindByName<Wpf.Ui.Controls.Button>(content, "CleanupExpandAllButton")!;
            var collapse = FindByName<Wpf.Ui.Controls.Button>(content, "CleanupCollapseAllButton")!;
            Assert.Same(viewModel.ExpandAllCommand, expand.Command);
            Assert.Same(viewModel.CollapseAllCommand, collapse.Command);
            Assert.Equal("Alle aufklappen (Strg+Plus)", expand.ToolTip);
            Assert.Equal("Alle zuklappen (Strg+Minus)", collapse.ToolTip);

            var bindings = window.InputBindings.OfType<System.Windows.Input.KeyBinding>().ToList();
            Assert.Contains(bindings, b => b.Key == System.Windows.Input.Key.OemPlus && b.Modifiers == System.Windows.Input.ModifierKeys.Control);
            Assert.Contains(bindings, b => b.Key == System.Windows.Input.Key.OemMinus && b.Modifiers == System.Windows.Input.ModifierKeys.Control);
        });
    }
}
