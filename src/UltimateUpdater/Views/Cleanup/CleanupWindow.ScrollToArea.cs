using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace UltimateUpdater.Views.Cleanup;

// The scroll half of a click on a "largest areas" row (CleanupViewModel.ShowAreaCommand).
public partial class CleanupWindow
{
    private void OnScrollToItemRequested(object? sender, string targetId)
    {
        // The section and the details open on the next layout pass; the row exists only after it.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_closed || FindItemShell(this, targetId) is not { } shell)
                return;

            shell.BringIntoView();
            FindDescendant<System.Windows.Controls.CheckBox>(shell, "ItemCheckBox")?.Focus();
        });
    }

    private static FrameworkElement? FindItemShell(DependencyObject parent, string targetId)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: "ItemShell", DataContext: CleanupItemViewModel item } shell && item.Target.Id == targetId)
                return shell;

            if (FindItemShell(child, targetId) is { } found)
                return found;
        }

        return null;
    }

    private static T? FindDescendant<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match && match.Name == name)
                return match;

            if (FindDescendant<T>(child, name) is { } found)
                return found;
        }

        return null;
    }
}
