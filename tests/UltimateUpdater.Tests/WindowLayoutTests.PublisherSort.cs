using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The publisher column title sorts like the date one: a hand cursor, a click binding, a focus stop for the keyboard and an arrow once it is the active column.</summary>
    [Fact]
    public void Publisher_header_is_a_sortable_click_target()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel("de");
            Populate(viewModel);
            viewModel.SortByCommand.Execute("publisher");
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, "main-publisher-sort-de", 1100, 700);

            var header = FindByName<StackPanel>(content, "SortHeaderPublisher");
            Assert.NotNull(header);
            Assert.Equal(Cursors.Hand, header!.Cursor);
            Assert.True(header.Focusable);
            Assert.True(header.ActualWidth > 0);
            var binding = header.InputBindings.OfType<MouseBinding>().Single();
            Assert.Same(viewModel.SortByCommand, binding.Command);
            Assert.Equal("publisher", binding.CommandParameter);
            Assert.Equal(viewModel.PublisherSortTooltip, header.ToolTip);
            Assert.Equal(" ▲", viewModel.PublisherSortGlyph);
        });

        AssertRendered(result);
    }
}
