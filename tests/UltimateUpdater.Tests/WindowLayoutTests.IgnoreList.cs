using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The "Ignored" filter chip carries the right click menu that opens the ignore list, and a tooltip with the hint line.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Ignored_chip_offers_the_ignore_list(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"ignored-chip-menu-{language}", 1000, 700);

            var chip = FindByName<ToggleButton>(content, "FilterIgnoredChip");
            Assert.NotNull(chip);
            var menu = chip!.ContextMenu;
            Assert.NotNull(menu);
            // A closed context menu sits outside the visual tree and gets its data context only when it opens.
            menu!.DataContext = chip.DataContext;
            var item = Assert.IsType<MenuItem>(Assert.Single(menu.Items));
            Assert.Equal("ManageIgnoredMenuItem", item.Name);
            Assert.Equal(viewModel.Loc["ManageIgnored"], item.Header);
            Assert.Same(viewModel.ShowIgnoreListCommand, item.Command);
            Assert.IsType<StackPanel>(chip.ToolTip);
        });
    }

    /// <summary>The list with all four groups (ignored versions and packages, postponed, always ticked), each row with its detail line.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Ignore_list_window_renders_all_four_groups(string language)
    {
        RenderResult? result = null;
        WpfHarness.OnUiThread(() =>
        {
            var (_, _, settings) = CreateMainViewModel(language);
            var since = new DateTimeOffset(2026, 5, 3, 10, 0, 0, TimeSpan.Zero);
            settings.Current.AddExclude("npm:eslint@9.0.0", new ExcludeInfo("ESLint", "npm", since));
            settings.Current.AddExclude("winget:Mozilla.Firefox", new ExcludeInfo("Mozilla Firefox", "winget", since));
            settings.Current.Snoozed["winget:Git.Git"] = DateTimeOffset.UtcNow.AddDays(2);
            settings.Current.AlwaysSelect.Add("winget:Microsoft.VisualStudioCode");

            var names = new Dictionary<string, string>
            {
                ["npm:eslint"] = "ESLint",
                ["winget:Git.Git"] = "Git",
                ["winget:Microsoft.VisualStudioCode"] = "Visual Studio Code",
            };
            var viewModel = new IgnoreListViewModel(settings, names);
            Assert.Equal(4, viewModel.Groups.Count);

            var window = new IgnoreListWindow(viewModel);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"ignore-list-groups-{language}", (int)window.Width, (int)window.MaxHeight);

            var groups = FindByName<ItemsControl>(content, "IgnoreGroups");
            Assert.NotNull(groups);
            Assert.Equal(4, groups!.Items.Count);
            Assert.True(groups.ActualHeight > 0);
        });

        AssertRendered(result);
    }
}

