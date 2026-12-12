using System.Globalization;
using System.Windows.Data;

namespace UltimateUpdater.Views.Converters;

/// <summary>
/// The width a docked element may take when its neighbour must keep at least ConverterParameter pixels: the
/// container's width minus the reserve. The footer docks its buttons and selection summary on the right and lets the
/// source pills fill the rest, but a wrapping panel asks for the full width of its items, so a long summary
/// left the pills a sliver and cut every one of them. Capping the right side makes it wrap instead.
/// Bind it to the ActualWidth of a container that does NOT depend on the capped element, or the layout would
/// oscillate.
/// </summary>
public sealed class ReserveWidthConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var width = value is double d && double.IsFinite(d) ? d : 0d;
        var reserve = parameter is string s
                      && double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var r)
            ? r
            : 0d;

        // Before the first layout pass everything measures 0 wide; that must not squeeze the element to nothing.
        return width <= 0d ? double.PositiveInfinity : Math.Max(0d, width - reserve);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        System.Windows.Data.Binding.DoNothing;
}
