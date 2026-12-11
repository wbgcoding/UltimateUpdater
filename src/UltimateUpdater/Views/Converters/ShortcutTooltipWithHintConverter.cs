using System;
using System.Globalization;
using System.Windows.Data;

namespace UltimateUpdater.Views.Converters;

/// <summary>
/// <see cref="ShortcutTooltipConverter"/>'s label with a hint line under it when there is one: values are the label
/// and the hint, the parameter is the shortcut's label key. Stays a plain string so the tooltip keeps the same
/// look as every other toolbar button's, and without a hint it is exactly the shortcut tooltip.
/// </summary>
public sealed class ShortcutTooltipWithHintConverter : IMultiValueConverter
{
    private static readonly ShortcutTooltipConverter Shortcut = new();

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var label = values.Length > 0 ? values[0] as string : null;
        var hint = values.Length > 1 ? values[1] as string : null;
        var tip = (string)Shortcut.Convert(label, typeof(string), parameter, culture);
        return string.IsNullOrEmpty(hint) ? tip : tip + "\n" + hint;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
