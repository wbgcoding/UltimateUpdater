namespace UltimateUpdater.ViewModels.Main;

// Selection by mouse and in bulk: a click on a row's body, a Shift+click range, and the actions that work on
// every ticked row at once.
public partial class MainViewModel
{
    /// <summary>The row of the last plain click, where a Shift+click range starts.</summary>
    private UpdateRowViewModel? _clickAnchor;

    /// <summary>
    /// A mouse click on a row's body: toggles its tick and makes it the anchor. With <paramref name="extendRange"/>
    /// (Shift) and an earlier click in the same list, every tickable row between the anchor and this one takes the
    /// anchor's state instead. A row that cannot be ticked (manual-only, ignored, snoozed, installing) ignores the
    /// click and is skipped inside a range. <paramref name="visibleRows"/> is the list the row sits in, in view order.
    /// </summary>
    public void ClickRow(UpdateRowViewModel row, IReadOnlyList<UpdateRowViewModel> visibleRows, bool extendRange)
    {
        if (!row.CanInstall)
            return;

        if (extendRange && _clickAnchor is { } anchor)
        {
            var from = IndexOf(visibleRows, anchor);
            var to = IndexOf(visibleRows, row);
            if (from >= 0 && to >= 0)
            {
                var (low, high) = from <= to ? (from, to) : (to, from);
                var range = new List<UpdateRowViewModel>();
                for (var i = low; i <= high; i++)
                {
                    if (visibleRows[i].CanInstall)
                        range.Add(visibleRows[i]);
                }

                SetSelected(range, anchor.IsSelected);
                RefreshSelectionState();
                return;
            }
        }

        _clickAnchor = row;
        row.IsSelected = !row.IsSelected;
    }

    private static int IndexOf(IReadOnlyList<UpdateRowViewModel> rows, UpdateRowViewModel row)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (ReferenceEquals(rows[i], row))
                return i;
        }

        return -1;
    }
}
