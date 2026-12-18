using System.Windows;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;
using System.Windows.Controls;

namespace UltimateUpdater.Views.Settings;

/// <summary>The page of the settings window. Below <see cref="TwoColumnMinWidth"/> it stacks its sections like a
/// vertical StackPanel; from that width they flow in two columns, in section order: the first sections down the left
/// column, the rest down the right one, split where the two columns come out about equally tall. A section is never
/// cut in two, and the tab order stays the section order (the left column top to bottom, then the right one).
/// The split follows the section heights while the page settles after opening, and is frozen by
/// <see cref="LockSplit"/> on the first user input, so opening a card never makes a whole section jump to the other
/// column; it is made anew when the layout enters two columns or a section appears or disappears.</summary>
public sealed class SectionColumnsPanel : Panel
{
    /// <summary>Panel width from which the sections take two columns.</summary>
    public const double TwoColumnMinWidth = 1240;

    /// <summary>Space between the two columns.</summary>
    public const double ColumnGap = 24;

    /// <summary>The page's first header sits 4 px below the top (ScanSection), every other header 16 px
    /// (SectionHeader style), so the right column starts this much higher to put both top headers on one line.</summary>
    public const double RightColumnLead = 12;

    // Visible sections placed in the left column (the rest go right); -1 = split not made yet.
    private int _leftCount = -1;
    private string _splitKey = "";
    private bool _locked;

    private const double SplitHysteresis = 8;

    /// <summary>Whether the last pass laid the sections out in two columns.</summary>
    public bool IsTwoColumns { get; private set; }

    /// <summary>Stops the split from following the section heights any further. The window calls it on the first
    /// click or key press, so opening a card never moves a whole section to the other column.</summary>
    public void LockSplit() => _locked = true;

    /// <summary>Whether a panel of this width lays out in two columns.</summary>
    public static bool UsesTwoColumns(double width) => !double.IsInfinity(width) && width >= TwoColumnMinWidth;

    protected override Size MeasureOverride(Size constraint)
    {
        IsTwoColumns = UsesTwoColumns(constraint.Width);
        var unbounded = double.PositiveInfinity;
        if (!IsTwoColumns)
        {
            _leftCount = -1;
            double width = 0, height = 0;
            foreach (UIElement child in InternalChildren)
            {
                child.Measure(new Size(constraint.Width, unbounded));
                width = Math.Max(width, child.DesiredSize.Width);
                height += child.DesiredSize.Height;
            }

            return new Size(width, height);
        }

        var columnWidth = ColumnWidth(constraint.Width);
        foreach (UIElement child in InternalChildren)
            child.Measure(new Size(columnWidth, unbounded));

        var shown = Shown();
        var heights = shown.Select(child => child.DesiredSize.Height).ToList();
        var key = string.Join(',', shown.Select(child => InternalChildren.IndexOf(child)));
        if (_leftCount < 0 || key != _splitKey)
        {
            _leftCount = BalancedSplit(heights);
            _splitKey = key;
            _locked = false;
        }
        else if (!_locked)
        {
            // The sections settle for a moment after the window opens (rows appear as the settings load), so the
            // split follows them until the user takes over; a change below a few pixels is not worth a move.
            var better = BalancedSplit(heights);
            if (TallerColumn(heights, better) < TallerColumn(heights, _leftCount) - SplitHysteresis)
                _leftCount = better;
        }

        return new Size(constraint.Width, Math.Max(Height(shown.Take(_leftCount)), Height(shown.Skip(_leftCount))));
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (!IsTwoColumns)
        {
            double top = 0;
            foreach (UIElement child in InternalChildren)
            {
                child.Arrange(new Rect(0, top, arrangeSize.Width, child.DesiredSize.Height));
                top += child.DesiredSize.Height;
            }

            return arrangeSize;
        }

        var columnWidth = ColumnWidth(arrangeSize.Width);
        double left = 0, right = -RightColumnLead;
        var placed = 0;
        foreach (var child in Shown())
        {
            var inLeft = placed++ < _leftCount;
            var height = child.DesiredSize.Height;
            if (inLeft)
            {
                child.Arrange(new Rect(0, left, columnWidth, height));
                left += height;
            }
            else
            {
                child.Arrange(new Rect(columnWidth + ColumnGap, right, columnWidth, height));
                right += height;
            }
        }

        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
                child.Arrange(new Rect(0, 0, 0, 0));
        }

        return arrangeSize;
    }

    private static double ColumnWidth(double width) => Math.Max(0, (width - ColumnGap) / 2);

    private List<UIElement> Shown() =>
        InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToList();

    private static double Height(IEnumerable<UIElement> sections) => sections.Sum(child => child.DesiredSize.Height);

    private static double TallerColumn(IReadOnlyList<double> heights, int leftCount) =>
        Math.Max(heights.Take(leftCount).Sum(), heights.Skip(leftCount).Sum());

    /// <summary>How many of the leading sections go in the left column so that the taller of the two columns is as
    /// short as possible; with equal results the left column keeps the more sections.</summary>
    internal static int BalancedSplit(IReadOnlyList<double> heights)
    {
        var total = heights.Sum();
        var best = heights.Count;
        var bestHeight = total;
        var left = total;
        for (var count = heights.Count; count >= 0; count--)
        {
            var taller = Math.Max(left, total - left);
            if (taller < bestHeight - 0.5)
            {
                bestHeight = taller;
                best = count;
            }

            if (count > 0)
                left -= heights[count - 1];
        }

        return best;
    }
}
