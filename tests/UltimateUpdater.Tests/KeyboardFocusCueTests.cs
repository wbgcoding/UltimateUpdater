using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using UltimateUpdater.Views.Behaviors;
using Xunit;

namespace UltimateUpdater.Tests;

/// <summary>
/// The keyboard focus cue: a navigation key switches it on for the whole window, a mouse or touch press switches
/// it off, and a context menu (its own popup tree) follows the same rule. Windows here are never shown.
/// </summary>
[Collection(WpfRenderCollection.Name)]
[Trait("Layer", "UI")]
public class KeyboardFocusCueTests
{
    [Fact]
    public void A_window_starts_without_the_cue_and_a_tab_key_switches_it_on_for_its_children()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, child) = NewWindow();
            using var source = MessageOnlySource();
            {
                PressMouse(child);
                Assert.False(KeyboardFocusCue.GetIsActive(window));

                PressKey(source, child, Key.Tab);

                Assert.True(KeyboardFocusCue.GetIsActive(window));
                Assert.True(KeyboardFocusCue.GetIsActive(child));
            }
        });
    }

    [Fact]
    public void A_mouse_press_switches_the_cue_off_again()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, child) = NewWindow();
            using var source = MessageOnlySource();
            {
                PressKey(source, child, Key.Down);
                Assert.True(KeyboardFocusCue.GetIsActive(child));

                PressMouse(child);

                Assert.False(KeyboardFocusCue.GetIsActive(window));
                Assert.False(KeyboardFocusCue.GetIsActive(child));
            }
        });
    }

    [Fact]
    public void A_key_that_does_not_move_focus_leaves_the_cue_alone()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (window, child) = NewWindow();
            using var source = MessageOnlySource();
            {
                PressKey(source, child, Key.A);

                Assert.False(KeyboardFocusCue.GetIsActive(window));
            }
        });
    }

    [Fact]
    public void A_context_menu_carries_its_own_cue_and_hands_it_to_its_items()
    {
        WpfHarness.OnUiThread(() =>
        {
            var item = new MenuItem { Header = "Open" };
            var menu = new ContextMenu();
            menu.Items.Add(item);
            using var source = MessageOnlySource();

            PressKey(source, menu, Key.Down);
            Assert.True(KeyboardFocusCue.GetIsActive(menu));
            Assert.True(KeyboardFocusCue.GetIsActive(item));

            PressMouse(menu);
            Assert.False(KeyboardFocusCue.GetIsActive(menu));
            Assert.False(KeyboardFocusCue.GetIsActive(item));
        });
    }

    [Theory]
    [InlineData(Key.Tab, ModifierKeys.None, true)]
    [InlineData(Key.Tab, ModifierKeys.Shift, true)]
    [InlineData(Key.Left, ModifierKeys.None, true)]
    [InlineData(Key.Right, ModifierKeys.None, true)]
    [InlineData(Key.Up, ModifierKeys.None, true)]
    [InlineData(Key.Down, ModifierKeys.None, true)]
    [InlineData(Key.Home, ModifierKeys.None, true)]
    [InlineData(Key.End, ModifierKeys.None, true)]
    [InlineData(Key.PageUp, ModifierKeys.None, true)]
    [InlineData(Key.PageDown, ModifierKeys.None, true)]
    [InlineData(Key.F, ModifierKeys.Alt, true)]
    [InlineData(Key.LeftAlt, ModifierKeys.None, true)]
    [InlineData(Key.A, ModifierKeys.None, false)]
    [InlineData(Key.Space, ModifierKeys.None, false)]
    [InlineData(Key.Enter, ModifierKeys.None, false)]
    [InlineData(Key.LeftCtrl, ModifierKeys.None, false)]
    public void Only_navigation_keys_and_access_keys_count(Key key, ModifierKeys modifiers, bool expected)
    {
        Assert.Equal(expected, KeyboardFocusCue.IsNavigationKey(key, modifiers));
    }

    private static (Window Window, FrameworkElement Child) NewWindow()
    {
        var child = new Button { Content = "Go" };
        var window = new Window
        {
            Content = child,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            Width = 120,
            Height = 80,
            ShowActivated = false,
        };
        return (window, child);
    }

    private static HwndSource MessageOnlySource() =>
        new(new HwndSourceParameters("cue-test") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0 });

    private static void PressKey(PresentationSource source, UIElement target, Key key)
    {
        target.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        });
    }

    private static void PressMouse(UIElement target)
    {
        target.RaiseEvent(new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent,
        });
    }
}
