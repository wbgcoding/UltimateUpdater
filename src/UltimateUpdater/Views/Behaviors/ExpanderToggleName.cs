using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace UltimateUpdater.Views.Behaviors;

/// <summary>
/// The library's default Expander template names its header toggle only from a plain string header;
/// an expander with a composed header (a grid of texts) leaves a screen reader with "toggle button".
/// Copies the given text onto that toggle once the template exists and whenever the text changes.
/// </summary>
public static class ExpanderToggleName
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(ExpanderToggleName), new PropertyMetadata(null, OnTextChanged));

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);
    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    private static readonly ConditionalWeakTable<Expander, EventHandler> Handlers = new();

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Expander expander) return;
        AutomationProperties.SetName(expander, e.NewValue as string ?? string.Empty);
        if (Apply(expander)) return;

        // The template can arrive after the text (the implicit style resolves once the expander joins
        // the tree), so layout passes retry until the toggle carries the name.
        var handler = Handlers.GetValue(expander, owner => (_, _) =>
        {
            if (Apply(owner) && Handlers.TryGetValue(owner, out var self)) owner.LayoutUpdated -= self;
        });
        expander.LayoutUpdated -= handler;
        expander.LayoutUpdated += handler;
    }

    private static bool Apply(Expander expander)
    {
        expander.ApplyTemplate();
        if (FindToggle(expander) is not { } toggle) return false;
        AutomationProperties.SetName(toggle, GetText(expander) ?? string.Empty);
        return true;
    }

    private static ToggleButton? FindToggle(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ToggleButton toggle) return toggle;
            if (FindToggle(child) is { } found) return found;
        }
        return null;
    }
}
