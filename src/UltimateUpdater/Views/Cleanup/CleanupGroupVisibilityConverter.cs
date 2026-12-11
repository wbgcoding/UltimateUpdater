using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace UltimateUpdater.Views.Cleanup;

/// <summary>
/// A group whose every member is hidden by <c>CleanupTarget.DefaultVisible</c> (and "show all categories"
/// is off) would be an empty card shell with a header and nothing under it. Two inputs, in that order:
/// <c>Items</c> (the group's own fixed member list), <c>ShowAllCategories</c> (the window's own toggle,
/// reached the same AncestorType=Window way <see cref="CleanupCardVisibilityConverter"/> already does).
/// The card shows only when at least one member is either one of the default-visible categories or the
/// toggle is open. An optional third bool, the group's own <c>IsVisibleUnderFilter</c>, hides it
/// while the search or a chip leaves none of its members on screen. An optional fourth bool, the group's
/// <c>KeepsWhenEmpty</c>, keeps the custom tasks section in the list without members, so its "Add task"
/// button stays reachable.
/// </summary>
public sealed class CleanupGroupVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values is not [IEnumerable items, bool showAllCategories, ..])
            return Visibility.Visible;

        if (values is [_, _, false])
            return Visibility.Collapsed;

        if (values is [_, _, _, true])
            return Visibility.Visible;

        foreach (var entry in items)
        {
            if (entry is CleanupItemViewModel item && (item.Target.DefaultVisible || showAllCategories))
                return Visibility.Visible;
        }

        return Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
