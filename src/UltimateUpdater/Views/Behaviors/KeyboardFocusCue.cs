using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace UltimateUpdater.Views.Behaviors;

/// <summary>
/// Tells the templates whether the last input in a window came from the keyboard. Our own focus cues (a ring, an
/// accent border, a revealed hover button) are drawn only while this is true, so clicking a row or a button with the
/// mouse no longer leaves a keyboard-style ring behind, while Tab and the arrow keys still show where focus is.
/// The property is set on the Window (and on a ContextMenu, which lives in its own popup tree) and inherited by
/// everything below. Every trigger on IsFocused, IsKeyboardFocused or IsKeyboardFocusWithin pairs with it in a
/// MultiTrigger (FocusCueXamlTests keeps it that way). Text boxes keep their caret and underline: those are not cues.
/// </summary>
public static class KeyboardFocusCue
{
    private static readonly DependencyPropertyKey IsActivePropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsActive", typeof(bool), typeof(KeyboardFocusCue),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>True while the last input in the window was a navigation key; false after a mouse or touch press.</summary>
    public static readonly DependencyProperty IsActiveProperty = IsActivePropertyKey.DependencyProperty;

    // The last device that spoke, app wide: a window that opens right after a key press (Enter on a button that
    // opens a dialog) starts with the cue on, one opened by a click starts without it.
    private static bool _lastInputWasKeyboard;

    static KeyboardFocusCue()
    {
        foreach (var type in new[] { typeof(Window), typeof(System.Windows.Controls.ContextMenu) })
        {
            EventManager.RegisterClassHandler(type, UIElement.PreviewKeyDownEvent, new System.Windows.Input.KeyEventHandler(OnPreviewKeyDown), true);
            EventManager.RegisterClassHandler(type, UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(OnPointerDown), true);
            EventManager.RegisterClassHandler(type, UIElement.PreviewTouchDownEvent, new EventHandler<TouchEventArgs>(OnPointerDown), true);
        }

        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded), true);
    }

    /// <summary>Runs the static constructor at startup, so the class handlers exist before the first window opens.</summary>
    public static void Register() => System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(KeyboardFocusCue).TypeHandle);

    public static bool GetIsActive(DependencyObject element) => (bool)element.GetValue(IsActiveProperty);

    /// <summary>Whether this key moves focus or opens access keys, i.e. whether it should switch the focus cue on.</summary>
    internal static bool IsNavigationKey(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Alt) != 0)
            return true;

        return key is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right
            or Key.Home or Key.End or Key.PageUp or Key.PageDown
            or Key.LeftAlt or Key.RightAlt;
    }

    private static void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IsNavigationKey(key, Keyboard.Modifiers))
            Set(sender, true);
    }

    private static void OnPointerDown(object? sender, RoutedEventArgs e) => Set(sender, false);

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) && sender is DependencyObject window)
            Apply(window, _lastInputWasKeyboard);
    }

    private static void Set(object? sender, bool active)
    {
        _lastInputWasKeyboard = active;
        if (sender is DependencyObject element)
            Apply(element, active);
    }

    private static void Apply(DependencyObject element, bool active)
    {
        if (GetIsActive(element) != active)
            element.SetValue(IsActivePropertyKey, active);
    }
}
