using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Views.Controls;

/// <summary>
/// A part of a template that exists only while <see cref="IsOn"/> is true: the part's template is instantiated
/// on switch-on and dropped on switch-off. A hidden element still costs its whole subtree in every row of a long
/// list; a host that is empty costs one visual. The part sees the host's DataContext like any child.
/// </summary>
public sealed class LazyPart : Decorator
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn), typeof(bool), typeof(LazyPart), new PropertyMetadata(false, (d, _) => ((LazyPart)d).Rebuild()));

    public static readonly DependencyProperty PartTemplateProperty = DependencyProperty.Register(
        nameof(PartTemplate), typeof(DataTemplate), typeof(LazyPart), new PropertyMetadata(null, (d, _) => ((LazyPart)d).Rebuild()));

    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    public DataTemplate? PartTemplate
    {
        get => (DataTemplate?)GetValue(PartTemplateProperty);
        set => SetValue(PartTemplateProperty, value);
    }

    private void Rebuild() =>
        Child = IsOn && PartTemplate?.LoadContent() is UIElement part ? part : null;
}
