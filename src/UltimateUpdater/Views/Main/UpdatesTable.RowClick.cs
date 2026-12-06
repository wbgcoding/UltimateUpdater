using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace UltimateUpdater.Views.Main;

// A click on a row's body ticks it; Shift+click ticks a range (the uninstaller's behaviour).
public partial class UpdatesTable
{
    /// <summary>
    /// Left button released on a row. Ticks the row that was hit (a Steam game inside its launcher's row counts
    /// as its own row), unless the click went to a button, a link, a text box, the row's context menu or anywhere
    /// outside the row. The second click of a double click is left alone: the first one already ticked, and the
    /// double click keeps its own action (<see cref="OnRowDoubleClick"/>).
    /// </summary>
    private void OnRowMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement container || e.OriginalSource is not DependencyObject source
            || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        var row = HitRow(source, container);
        if (row is null)
            return;

        // A child row's click belongs to the child only, not also to the row that carries it.
        if (!ReferenceEquals(row, container.DataContext))
            e.Handled = true;

        if (e.ClickCount > 1 || IsInteractive(source, container))
            return;

        var list = ListHolding(source, row);
        if (list is null)
            return;

        viewModel.ClickRow(row, list, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
    }

    /// <summary>The row under the click: the data context of the nearest element, which inside a nested list is the child, not the row carrying it.</summary>
    private static UpdateRowViewModel? HitRow(DependencyObject source, FrameworkElement container)
    {
        for (var current = source; current is not null; current = ParentOf(current))
        {
            if (current is FrameworkElement { DataContext: UpdateRowViewModel row })
                return row;

            if (ReferenceEquals(current, container))
                break;
        }

        return container.DataContext as UpdateRowViewModel;
    }

    /// <summary>The rows of the list the hit row belongs to, in the order shown: the table itself, or a sub-list's own items.</summary>
    private static IReadOnlyList<UpdateRowViewModel>? ListHolding(DependencyObject source, UpdateRowViewModel row)
    {
        for (var current = ParentOf(source); current is not null; current = ParentOf(current))
        {
            if (current is ItemsControl items && items.Items.Contains(row))
                return items.Items.OfType<UpdateRowViewModel>().ToList();
        }

        return null;
    }

    /// <summary>True when the click landed on something with a click of its own, or outside the row altogether (a context menu opened from it lives in a popup).</summary>
    private static bool IsInteractive(DependencyObject source, FrameworkElement container)
    {
        for (var current = source; current is not null; current = ParentOf(current))
        {
            if (ReferenceEquals(current, container))
                return false;

            if (current is System.Windows.Controls.Primitives.ButtonBase or Hyperlink or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.Primitives.ScrollBar or Thumb or System.Windows.Controls.MenuItem
                or System.Windows.Controls.ContextMenu)
                return true;
        }

        return true;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);
}
