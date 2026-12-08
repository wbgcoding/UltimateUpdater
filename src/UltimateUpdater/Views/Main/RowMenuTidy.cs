using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MenuItem = System.Windows.Controls.MenuItem;

namespace UltimateUpdater.Views.Main;

/// <summary>
/// Keeps a menu whose entries show and hide per row free of empty leftovers: a submenu with no visible child
/// is hidden, and a separator is shown only between two visible entries. Run when the menu opens, after the
/// row's bindings have set each entry's visibility.
/// </summary>
internal static class RowMenuTidy
{
    public static void Tidy(ItemsControl menu)
    {
        foreach (var submenu in menu.Items.OfType<MenuItem>())
        {
            if (submenu.Items.Count == 0)
                continue;

            Tidy(submenu);

            // A submenu whose own visibility is bound (the snooze entry) keeps its binding: its children are fixed.
            if (!BindingOperations.IsDataBound(submenu, UIElement.VisibilityProperty))
            {
                submenu.Visibility = submenu.Items.OfType<UIElement>().Any(IsShown)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        var seenEntry = false;
        Separator? pending = null;
        foreach (var item in menu.Items.OfType<UIElement>())
        {
            if (item is Separator separator)
            {
                separator.Visibility = Visibility.Collapsed;
                if (seenEntry)
                    pending = separator;
            }
            else if (IsShown(item))
            {
                if (pending is not null)
                {
                    pending.Visibility = Visibility.Visible;
                    pending = null;
                }

                seenEntry = true;
            }
        }
    }

    private static bool IsShown(UIElement item) => item is not Separator && item.Visibility == Visibility.Visible;
}
