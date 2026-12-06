using CommunityToolkit.Mvvm.Input;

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

    /// <summary>The ticked rows on screen, in view order.</summary>
    private List<UpdateRowViewModel> TickedRows() => VisibleRows.Where(r => r.IsSelected).ToList();

    /// <summary>Ignores every ticked row that is not ignored yet, by the same key rule as the row's own Ignore (a manual-open row as a whole package, an update row by its offered version). One save and one re-filter for the lot; the rows are unticked.</summary>
    [RelayCommand]
    private void IgnoreSelected()
    {
        var rows = TickedRows();
        if (rows.Count == 0)
            return;

        var changed = rows.Where(r => !IsIgnored(r.Item)).ToList();
        var before = CaptureMarks(changed);
        foreach (var row in changed)
        {
            MarkIgnored(row);
            ReseatInVisible(row);
        }

        FinishBulkChange(rows);
        if (changed.Count > 0)
            ShowUndoFor(before, UndoIgnoredText(changed));
    }

    /// <summary>Postpones every ticked row ("day", "week" or "month", as in the row menu). An ignored row becomes snoozed instead; one save and one re-filter for the lot; the rows are unticked.</summary>
    [RelayCommand]
    private void SnoozeSelected(string? duration)
    {
        var rows = TickedRows();
        if (rows.Count == 0)
            return;

        var before = CaptureMarks(rows);
        foreach (var row in rows)
        {
            MarkSnoozed(row, duration ?? "day");
            ReseatInVisible(row);
        }

        FinishBulkChange(rows);
        ShowUndoFor(before, UndoSnoozedText(rows));
    }

    private void FinishBulkChange(List<UpdateRowViewModel> rows)
    {
        SetSelected(rows, false);
        Persist();
        IgnoreMarksChanged?.Invoke();
        ApplyFilter();
        RefreshHeader();
        RefreshSelectionState();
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
