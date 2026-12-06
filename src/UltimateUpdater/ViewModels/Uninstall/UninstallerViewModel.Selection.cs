using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// The selection rules. A row's own click may tick any selectable row, a Risky one included. Every bulk way to tick
/// (the header box, Ctrl+A, a Shift range) skips Risky rows, so a Risky row is only ever ticked by a deliberate click on
/// it. A row with Selectable false (this app, an entry with no way to remove it) cannot be ticked at all. Ticks live on
/// the rows, so they survive a tab switch, a search and a fresh read.
/// </summary>
public sealed partial class UninstallerViewModel
{
    private bool _bulkChange;
    private bool _filterNeedsRefresh;

    /// <summary>The ticked rows, in table order, across every tab.</summary>
    public IReadOnlyList<UninstallRowViewModel> SelectedRows =>
        _all.Where(row => row.IsSelected && row.Selectable).ToList();

    public int SelectedCount => _all.Count(row => row.IsSelected && row.Selectable);

    public bool HasSelection => SelectedCount > 0;

    /// <summary>True once every row on show comes from a full read; a run never starts on the saved listing's plans.</summary>
    public bool IsListConfirmed => !IsLoading && _all.All(row => row.IsVerified);

    /// <summary>Whether the uninstall button works: something is ticked, the list is confirmed and no run is going.</summary>
    public bool CanUninstall => HasSelection && !IsBusy && IsListConfirmed;

    /// <summary>"3 selected · 1.2 GB": the count and, when known, the space the ticked entries take.</summary>
    public string SelectionText
    {
        get
        {
            var size = _all.Where(row => row.IsSelected && row.Selectable).Sum(row => row.SizeBytes ?? 0);
            return size > 0
                ? string.Format(Loc["UninstallerSelectedCountSize"], SelectedCount, ByteSize.Format(size))
                : string.Format(Loc["UninstallerSelectedCount"], SelectedCount);
        }
    }

    /// <summary>Said beside the count while ticks exist but the list is still being read: the button waits for it.</summary>
    public bool ShowsWaitingForList => HasSelection && !IsListConfirmed && !IsBusy;

    /// <summary>The uninstall button's text, with the count once something is ticked.</summary>
    public string UninstallButtonText => HasSelection
        ? string.Format(Loc["UninstallerButtonCount"], SelectedCount)
        : Loc["UninstallerButton"];

    /// <summary>
    /// The header box over the active tab's rows on show: ticked when every row a bulk tick may take is ticked, empty when
    /// no row is ticked, the third state in between.
    /// </summary>
    public bool? HeaderCheckState
    {
        get
        {
            var shown = ActiveSection.Rows;
            var eligible = Bulk(shown);
            var tickedCount = shown.Count(row => row.IsSelected);
            if (tickedCount == 0)
                return false;

            return eligible.Count > 0 && eligible.All(row => row.IsSelected) ? true : null;
        }
        set => SelectAll();
    }

    /// <summary>Whether the header box can do anything: the tab shows a row a bulk tick may take, or a ticked one.</summary>
    public bool CanUseHeaderCheck => !IsBusy && ActiveSection.Rows.Any(row => row.IsSelected || (row.Selectable && !row.IsRisky && !row.IsOwn));

    private void OnRowSelectionChanged(UninstallRowViewModel row)
    {
        if (row.State == UninstallRowState.Idle && Filter.IsActive && !Filter.Passes(row, FilterToday, SuggestedKeys))
            _filterNeedsRefresh = true;

        if (!_bulkChange)
            FinishSelectionChange();
    }

    private void UpdateSelectionState()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(IsListConfirmed));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(ShowsWaitingForList));
        OnPropertyChanged(nameof(UninstallButtonText));
        OnPropertyChanged(nameof(ShowsChangeButton));
        OnPropertyChanged(nameof(ShowsRepairButton));
        OnPropertyChanged(nameof(HeaderCheckState));
        OnPropertyChanged(nameof(CanUseHeaderCheck));
        UninstallSelectedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Applies one bulk change and notifies once.</summary>
    private void SetTicked(IEnumerable<UninstallRowViewModel> rows, bool ticked)
    {
        _bulkChange = true;
        try
        {
            foreach (var row in rows)
                row.IsSelected = ticked;
        }
        finally
        {
            _bulkChange = false;
        }

        FinishSelectionChange();
    }

    private void FinishSelectionChange()
    {
        if (_filterNeedsRefresh)
        {
            _filterNeedsRefresh = false;
            Refresh();
        }

        UpdateSelectionState();
    }

    /// <summary>The rows a bulk tick may take: selectable, not Risky and not this app itself (that one is only ever ticked by its own click).</summary>
    private static List<UninstallRowViewModel> Bulk(IEnumerable<UninstallRowViewModel> rows) =>
        rows.Where(row => row.Selectable && !row.IsRisky && !row.IsOwn).ToList();

    /// <summary>
    /// The header box and Ctrl+A: ticks every row of the active tab on show that a bulk tick may take; with all of those
    /// already ticked (or none there, as in a tab of Risky rows only) it unticks every row on show instead (Risky ones
    /// too: clearing is never risky).
    /// </summary>
    [RelayCommand]
    private void SelectAll()
    {
        if (IsBusy)
            return;

        SelectionNote = string.Empty;
        var shown = ActiveSection.Rows.ToList();
        var eligible = Bulk(shown);
        if (eligible.All(row => row.IsSelected))
            SetTicked(shown.Where(row => row.IsSelected), false);
        else
            SetTicked(eligible, true);
    }

    /// <summary>Unticks everything in every tab, Risky rows too.</summary>
    [RelayCommand]
    private void ClearSelection()
    {
        if (IsBusy)
            return;

        SelectionNote = string.Empty;
        SetTicked(_all.Where(row => row.IsSelected), false);
    }

    /// <summary>Shift+click: ticks the non-Risky, selectable rows from <paramref name="anchor"/> to <paramref name="target"/> in the order <paramref name="shown"/> lists them.</summary>
    public void SelectRange(IReadOnlyList<UninstallRowViewModel> shown, UninstallRowViewModel anchor, UninstallRowViewModel target)
    {
        if (IsBusy)
            return;

        var list = shown.ToList();
        var from = list.IndexOf(anchor);
        var to = list.IndexOf(target);
        if (from < 0 || to < 0)
            return;

        var (low, high) = from <= to ? (from, to) : (to, from);
        SetTicked(Bulk(list.Skip(low).Take(high - low + 1)), true);
    }

    /// <summary>Space on the focused row: toggles it like its own click (a Risky row included).</summary>
    public void ToggleRows(IReadOnlyList<UninstallRowViewModel> rows)
    {
        if (IsBusy || rows.Count == 0)
            return;

        SelectionNote = string.Empty;
        if (rows.Count == 1)
        {
            if (rows[0].Selectable)
                rows[0].IsSelected = !rows[0].IsSelected;

            return;
        }

        var eligible = Bulk(rows);
        if (eligible.Count > 0)
            SetTicked(eligible, !eligible.All(row => row.IsSelected));
    }

    /// <summary>The row of the last plain click, where a Shift+click range starts.</summary>
    private UninstallRowViewModel? _clickAnchor;

    /// <summary>
    /// A mouse click on a row, wherever on it: toggles the row's tick (a row that cannot be removed ignores it). With
    /// <paramref name="extendRange"/> (Shift) and an earlier click in the same list, ticks the range from there instead,
    /// Risky rows excepted. <paramref name="shown"/> is the list the row sits in.
    /// </summary>
    public void ClickRow(UninstallRowViewModel row, IReadOnlyList<UninstallRowViewModel> shown, bool extendRange)
    {
        if (IsBusy || !row.Selectable)
            return;

        SelectionNote = string.Empty;
        if (extendRange && _clickAnchor is not null && shown.Contains(_clickAnchor) && shown.Contains(row))
        {
            SelectRange(shown, _clickAnchor, row);
            return;
        }

        _clickAnchor = row;
        row.IsSelected = !row.IsSelected;
    }

    /// <summary>The ticked rows that need the extra acknowledgement before a run.</summary>
    public IReadOnlyList<UninstallRowViewModel> SelectedRiskyRows => SelectedRows.Where(row => row.IsRisky).ToList();
}
