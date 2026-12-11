using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// At the minimum width the footer's pill list shares the row with a long selection summary and gets very
    /// little room: every pill (and the summary pill) must shrink to that room, with the name ending in an
    /// ellipsis, instead of holding its full width and being cut mid-letter.
    /// </summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Main_window_pills_shrink_to_the_footer_room_at_the_minimum_width(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            Populate(viewModel);
            viewModel.ProviderStatuses.Clear();
            AddStatus(viewModel, "scoop", ProviderScanState.Error, 0, "mock failure");
            AddStatus(viewModel, "winget", ProviderScanState.Done, 4);
            AddStatus(viewModel, "windowsupdate", ProviderScanState.Done, 2, category: UpdateCategory.SystemAndDrivers);
            AddStatus(viewModel, "pip", ProviderScanState.Done, 2, category: UpdateCategory.DeveloperTools);
            AddStatus(viewModel, "npm", ProviderScanState.Done, 0, category: UpdateCategory.DeveloperTools);
            viewModel.SelectAllCommand.Execute(null);

            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            var width = (int)window.MinWidth;
            WpfHarness.RenderWindow(window, $"main-pills-narrow-{language}", width, (int)window.MinHeight, scale: 1.25);

            var pills = FindAllByName<Border>(content, "PillBorder").Concat(FindAllByName<Border>(content, "PillsSummaryBorder"))
                .Where(pill => pill.Visibility == Visibility.Visible && pill.ActualWidth > 0)
                .ToList();
            Assert.NotEmpty(pills);

            foreach (var pill in pills)
            {
                // Nothing inside the pill reaches past its inner edge: a child that was measured without a limit
                // is arranged at its full width and the pill's clip cuts it mid-letter.
                var pillLeft = pill.TransformToAncestor(content).Transform(new Point(0, 0)).X;
                var innerRight = pillLeft + pill.ActualWidth - pill.Padding.Right - pill.BorderThickness.Right;
                foreach (var part in FindAllDescendants<FrameworkElement>(pill).Where(part => part.ActualWidth > 0))
                {
                    var partRight = part.TransformToAncestor(content).Transform(new Point(0, 0)).X + part.ActualWidth;
                    Assert.True(partRight <= innerRight + 0.5,
                        $"in pill '{System.Windows.Automation.AutomationProperties.GetName(pill)}' a {part.GetType().Name} ends at {partRight:0}, the pill's inner edge is {innerRight:0}");
                }

                var right = pill.TransformToAncestor(content).Transform(new Point(0, 0)).X + pill.ActualWidth;
                Assert.True(right <= width + 0.5, "a pill leaves the window");
            }
        });
    }
}
