using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>Never shown; only gives <see cref="KeyEventArgs"/>'s constructor a valid input source.</summary>
    private static readonly PresentationSource EscapeInputSource =
        new HwndSource(new HwndSourceParameters("SearchEscapeTests") { WindowStyle = 0, Width = 0, Height = 0 });

    private static KeyEventArgs PressEscapeIn(UIElement target)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, EscapeInputSource, 0, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        target.RaiseEvent(args);
        return args;
    }

    [Fact]
    public void Escape_clears_the_search()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel("en");
            Populate(viewModel);
            var window = new MainWindow(viewModel, theme, settings);
            ((FrameworkElement)window.Content).UpdateLayout();

            viewModel.SearchQuery = "fire";
            window.SearchBox.Text = "fire";

            var args = PressEscapeIn(window.SearchBox);

            Assert.True(args.Handled);
            Assert.Equal("", viewModel.SearchQuery);
        });
    }

    [Fact]
    public void Escape_on_empty_search_moves_to_the_table()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel("en");
            Populate(viewModel);
            var window = new MainWindow(viewModel, theme, settings);
            ((FrameworkElement)window.Content).UpdateLayout();
            Assert.Equal("", window.SearchBox.Text);

            // The key is consumed (it must not fall through to anything else) and the query stays empty.
            // The focus move itself needs a shown window, which this harness never has (see
            // TryFocusSearch_reports_failure_when_the_search_box_cannot_take_focus); that part is a VM drive.
            var args = PressEscapeIn(window.SearchBox);

            Assert.True(args.Handled);
            Assert.Equal("", viewModel.SearchQuery);
        });
    }
}
