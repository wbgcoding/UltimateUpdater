using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using UltimateUpdater.Views.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>Render checks for the uninstaller's per-row menu and the buttons that sit next to a row.</summary>
public partial class WindowLayoutTests
{
    /// <summary>The context menu of the first row of the window, built from the row template.</summary>
    private static ContextMenu FirstRowMenu(FrameworkElement content)
    {
        var list = FindByName<ListBox>(content, "RowList")!;
        var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        Assert.NotNull(item);
        var holder = FindAllDescendants<FrameworkElement>(item).First(element => element.ContextMenu is not null);
        return holder.ContextMenu!;
    }

    [Fact]
    public void Uninstaller_row_context_menu_has_its_entries_including_repair_and_change()
    {
        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme("dark");

            var window = new UninstallerWindow(CreateUninstallerViewModel());
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "uninstaller-row-menu", (int)window.Width, (int)window.Height);

            var menu = FirstRowMenu(content);
            var entries = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(6, entries.Count);
        });
    }

    [Theory]
    [InlineData("de", "dark")]
    [InlineData("en", "light")]
    public void Uninstaller_window_shows_the_Windows_apps_button_on_a_locked_row(string language, string theme)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var window = new UninstallerWindow(CreateUninstallerViewModel());
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-locked-{theme}-{language}", (int)window.Width, (int)window.Height);

            var buttons = FindAllDescendants<FrameworkElement>(content)
                .Where(element => element.Name == "OpenWindowsAppsButton" && element.ActualWidth > 0 && element.ActualHeight > 0)
                .ToList();
            Assert.NotEmpty(buttons);
            foreach (var button in buttons)
            {
                var origin = button.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + button.ActualWidth <= content.ActualWidth + 0.5, "the button leaves the window");
                var info = FindAllDescendants<FrameworkElement>((FrameworkElement)button.Parent).First(element => element.Name == "InfoLine");
                var infoOrigin = info.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(infoOrigin.X + info.ActualWidth <= origin.X + 0.5, "the button overlaps the info line");
            }
        });

        AssertRendered(result);
    }

    /// <summary>One ticked row with a change window and a repair: both buttons show at the narrowest size, inside the window and apart from the other bottom bar parts.</summary>
    [Theory]
    [InlineData("de", "dark")]
    [InlineData("en", "light")]
    public void Uninstaller_window_shows_repair_and_change_for_a_single_clicked_row(string language, string theme)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var program = UninstallerViewModelTests.Listing("Alpha Editor", size: 120L * 1024 * 1024, publisher: "Acme");
            program = program with
            {
                Entry = program.Entry with
                {
                    ModifyPath = @"""C:\Program Files\Alpha\setup.exe"" /modify",
                    MsiProductCode = "{12345678-ABCD-4EF0-9A1B-0123456789AB}",
                },
            };
            var viewModel = new UninstallerViewModel(new StaticUninstallerBackend([program]), new LoggingService());
            viewModel.LoadAsync().GetAwaiter().GetResult();
            viewModel.RowActions.PlanChange = _ => new UninstallPlan { Method = UninstallMethod.Change, Executable = @"C:\Program Files\Alpha\setup.exe", Interactive = true };
            viewModel.RowActions.PlanRepair = _ => new UninstallPlan { Method = UninstallMethod.Repair, Executable = @"C:\Windows\System32\msiexec.exe", Interactive = true };
            viewModel.AllRows.Single().IsSelected = true;

            var window = new UninstallerWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstaller-repair-change-{theme}-{language}", (int)window.MinWidth, (int)window.MinHeight);

            var repair = FindByName<FrameworkElement>(content, "RepairButton")!;
            var change = FindByName<FrameworkElement>(content, "ChangeButton")!;
            var uninstall = FindByName<FrameworkElement>(content, "UninstallButton")!;
            var selection = FindByName<FrameworkElement>(content, "SelectionLine")!;
            foreach (var button in new[] { repair, change })
            {
                Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0, "the button is not shown");
                var origin = button.TransformToAncestor(content).Transform(new Point(0, 0));
                Assert.True(origin.X >= 0 && origin.X + button.ActualWidth <= content.ActualWidth + 0.5, "the button leaves the window");
            }

            double Left(FrameworkElement element) => element.TransformToAncestor(content).Transform(new Point(0, 0)).X;
            Assert.True(Left(repair) + repair.ActualWidth <= Left(change) + 0.5, "Repair overlaps Change");
            Assert.True(Left(change) + change.ActualWidth <= Left(uninstall) + 0.5, "Change overlaps Uninstall");
            Assert.True(Left(selection) + selection.ActualWidth <= Left(repair) + 0.5, "the selection text overlaps Repair");
        });

        AssertRendered(result);
    }
}
