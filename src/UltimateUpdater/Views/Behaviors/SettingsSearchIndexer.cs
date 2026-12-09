using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.Views.Behaviors;

public static class SettingsSearchIndexer
{
    public static readonly DependencyProperty IsCardTitleProperty = DependencyProperty.RegisterAttached(
        "IsCardTitle", typeof(bool), typeof(SettingsSearchIndexer), new PropertyMetadata(false));
    public static readonly DependencyProperty IsSectionHeaderProperty = DependencyProperty.RegisterAttached(
        "IsSectionHeader", typeof(bool), typeof(SettingsSearchIndexer), new PropertyMetadata(false));
    public static bool GetIsCardTitle(DependencyObject value) => (bool)value.GetValue(IsCardTitleProperty);
    public static void SetIsCardTitle(DependencyObject value, bool flag) => value.SetValue(IsCardTitleProperty, flag);
    public static bool GetIsSectionHeader(DependencyObject value) => (bool)value.GetValue(IsSectionHeaderProperty);
    public static void SetIsSectionHeader(DependencyObject value, bool flag) => value.SetValue(IsSectionHeaderProperty, flag);

    public static IReadOnlyList<SettingsSearchEntry> Build(DependencyObject root)
    {
        var nodes = Walk(root).ToList();
        var section = string.Empty;
        var result = new List<SettingsSearchEntry>();
        foreach (var node in nodes)
        {
            if (node is TextBlock header && GetIsSectionHeader(header)) section = header.Text;
            if (node is not TextBlock title || !GetIsCardTitle(title)) continue;
            var anchor = FindCard(title);
            if (anchor is null) continue;
            var text = string.Join(" ", Walk(anchor).OfType<FrameworkElement>().SelectMany(element =>
            {
                var parts = new List<string>();
                if (element is TextBlock block && ReferenceEquals(block.Style, block.TryFindResource("CardDesc"))) parts.Add(block.Text);
                if (element.ToolTip is string tip) parts.Add(tip);
                return parts;
            }));
            result.Add(new SettingsSearchEntry(section, title.Text, text, anchor));
        }
        return result;
    }

    private static Border? FindCard(DependencyObject node)
    {
        for (var parent = LogicalTreeHelper.GetParent(node); parent is not null; parent = LogicalTreeHelper.GetParent(parent))
            if (parent is Border border && ReferenceEquals(border.Style, border.TryFindResource("Card"))) return border;
        return null;
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var descendant in Walk(child)) yield return descendant;
    }
}
