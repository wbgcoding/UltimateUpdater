using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// The main table's column layout: which columns are hidden, pinned or collapsed, their widths, and the saved layout.
public partial class MainViewModel
{
    /// <summary>The main table's column list for the shared chooser (<see cref="ColumnChooser"/>). Check, icon and action are structural and never offered; Name may not be hidden.</summary>
    public static IReadOnlyList<ColumnDescriptor> MainTableColumns { get; } =
    [
        new("name", () => LocalizationService.Instance["ColumnName"], CanHide: false),
        new("date", () => LocalizationService.Instance["ColumnDate"], CanHide: true),
        new("version", () => LocalizationService.Instance["ColumnVersion"], CanHide: true),
        new("size", () => LocalizationService.Instance["ColumnSize"], CanHide: true),
        new("publisher", () => LocalizationService.Instance["ColumnPublisher"], CanHide: true),
    ];

    /// <summary>Which hideable columns start hidden on a fresh install; also what "Reset columns" restores. Empty: every column shows by default. Only <see cref="TableLayoutState.ShownColumns"/> counts as "shown", never silence about an id.</summary>
    private static readonly HashSet<string> DefaultHiddenMainColumns = new(StringComparer.Ordinal);

    /// <summary>The default width of each hideable main-table column, restored when it is shown again.</summary>
    private static readonly Dictionary<string, double> MainColumnDefaultWidths = new(StringComparer.Ordinal)
    {
        ["date"] = 104,
        ["version"] = 168,
        ["size"] = 96,
        ["publisher"] = 120,
    };

    /// <summary>Which App.xaml GridLength resource each hideable column's width lives in; the header row and every row template (MainWindow.xaml) share it, so one entry collapses or restores the column everywhere.</summary>
    private static readonly Dictionary<string, string> MainColumnResourceKeys = new(StringComparer.Ordinal)
    {
        ["date"] = "ColWidthDate",
        ["version"] = "ColWidthVersion",
        ["size"] = "ColWidthSize",
        ["publisher"] = "ColWidthPublisher",
    };

    /// <summary>The columns the user hid (or that start hidden); the persisted choice.</summary>
    private readonly HashSet<string> _hiddenMainColumns = new(DefaultHiddenMainColumns, StringComparer.Ordinal);

    /// <summary>Columns the user ticked in the chooser: shown even while no row has a value. Persisted as is (<see cref="TableLayoutState.PinnedColumns"/>).</summary>
    private readonly HashSet<string> _pinnedMainColumns = new(StringComparer.Ordinal);

    /// <summary>Columns hidden only because no row has a value for them. Derived from the table, never persisted; recomputed once per change of the row set.</summary>
    private readonly HashSet<string> _autoHiddenMainColumns = new(StringComparer.Ordinal);

    /// <summary>The columns that disappear while empty; version always has a value, name and the structural columns are never data columns.</summary>
    private static readonly string[] AutoHideableMainColumns = ["date", "size", "publisher"];

    /// <summary>Effective state: hidden by the user, or empty and not pinned. The chooser shows it unticked and it collapses the column.</summary>
    public bool IsMainColumnHidden(string columnId) =>
        _hiddenMainColumns.Contains(columnId) || _autoHiddenMainColumns.Contains(columnId);

    /// <summary>Columns collapsed only because the table is too narrow to leave the Name column its minimum. Derived from the table width, never persisted and never shown in the chooser (it keeps the user's own choice).</summary>
    private readonly HashSet<string> _narrowHiddenMainColumns = new(StringComparer.Ordinal);

    /// <summary>The header grid's width as last reported by the view; 0 until the table is laid out, which collapses nothing.</summary>
    private double _mainTableWidth;

    /// <summary>The widths of the lanes that never collapse (check 44, icon 36, action 176); in step with the ColWidth resources in App.xaml.</summary>
    internal const double MainFixedLaneWidth = 44 + 36 + 176;

    /// <summary>The Name column's width below which Publisher collapses.</summary>
    internal const double NameWidthBeforePublisherCollapses = 180;

    /// <summary>The Name column's width below which Date collapses too (after Publisher).</summary>
    internal const double NameWidthBeforeDateCollapses = 180;

    /// <summary>Which of the shown columns the narrow rule collapses for a table <paramref name="tableWidth"/> wide: Publisher while Name would get under 180 px, then Date while it would still get under 180 px. Pure; <paramref name="isShown"/> answers the user and auto-empty reasons only, so the result depends on the width alone and a widening window brings the columns back.</summary>
    internal static IReadOnlySet<string> NarrowHiddenColumns(double tableWidth, Func<string, bool> isShown)
    {
        var collapsed = new HashSet<string>(StringComparer.Ordinal);
        if (tableWidth <= 0)
            return collapsed;

        double NameWidth()
        {
            var fixedWidth = MainFixedLaneWidth;
            foreach (var (id, width) in MainColumnDefaultWidths)
            {
                if (isShown(id) && !collapsed.Contains(id))
                    fixedWidth += width;
            }

            return tableWidth - fixedWidth;
        }

        if (isShown("publisher") && NameWidth() < NameWidthBeforePublisherCollapses)
            collapsed.Add("publisher");

        if (isShown("date") && NameWidth() < NameWidthBeforeDateCollapses)
            collapsed.Add("date");

        return collapsed;
    }

    /// <summary>The view reports the header grid's width (SizeChanged). Cheap: the columns are only rewritten when the collapsed set actually changes.</summary>
    public void SetMainTableWidth(double width)
    {
        if (Math.Abs(width - _mainTableWidth) < 0.5)
            return;

        _mainTableWidth = width;
        RecomputeNarrowHiddenMainColumns();
    }

    private void RecomputeNarrowHiddenMainColumns()
    {
        if (NarrowHiddenColumns(_mainTableWidth, id => !IsMainColumnHidden(id)).SetEquals(_narrowHiddenMainColumns))
            return;

        ApplyMainColumnWidths();
    }

    /// <summary>Wired to the chooser button in MainWindow.xaml. Ticking a column pins it (shown even when empty); unticking one, pinned or not, unpins it and hides it as the user's choice.</summary>
    public void SetMainColumnHidden(string columnId, bool hidden)
    {
        if (hidden)
        {
            _hiddenMainColumns.Add(columnId);
            _pinnedMainColumns.Remove(columnId);
        }
        else
        {
            _hiddenMainColumns.Remove(columnId);
            if (AutoHideableMainColumns.Contains(columnId))
                _pinnedMainColumns.Add(columnId);
        }

        RecomputeAutoHiddenMainColumns();
        ApplyMainColumnWidths();
        SaveMainTableLayout();
    }

    public void ResetMainColumns()
    {
        _hiddenMainColumns.Clear();
        _hiddenMainColumns.UnionWith(DefaultHiddenMainColumns);
        _pinnedMainColumns.Clear();
        RecomputeAutoHiddenMainColumns();
        ApplyMainColumnWidths();
        SaveMainTableLayout();
    }

    /// <summary>One pass over the rows the table shows (passing the filters, not folded into another), run once per <see cref="ApplyFilter"/>, never per row. Stops once every still-empty column has been seen with a value. Applies the widths only when the auto-hidden set changed.</summary>
    private void RecomputeAutoHiddenMainColumns()
    {
        var empty = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in AutoHideableMainColumns)
        {
            if (!_pinnedMainColumns.Contains(id))
                empty.Add(id);
        }

        foreach (var row in _visible)
        {
            if (empty.Count == 0)
                break;

            if (row.HasPublishDate)
                empty.Remove("date");
            if (row.HasDownloadSize)
                empty.Remove("size");
            if (row.HasPublisher)
                empty.Remove("publisher");
        }

        if (_autoHiddenMainColumns.SetEquals(empty))
            return;

        _autoHiddenMainColumns.Clear();
        _autoHiddenMainColumns.UnionWith(empty);
        ApplyMainColumnWidths();
    }

    /// <summary>A row gained a date, size or publisher (enrichment lands after the row appeared): when that column is auto-hidden, look again. Free once the column is visible.</summary>
    private void OnRowColumnDataChanged(string? propertyName)
    {
        var columnId = propertyName switch
        {
            nameof(UpdateRowViewModel.HasPublishDate) => "date",
            nameof(UpdateRowViewModel.HasDownloadSize) => "size",
            nameof(UpdateRowViewModel.HasPublisher) => "publisher",
            _ => null,
        };

        if (columnId is not null && _autoHiddenMainColumns.Contains(columnId))
            RecomputeAutoHiddenMainColumns();
    }

    /// <summary>Writes the hidden sets (user, auto-empty, narrow) into the shared App.xaml GridLength resources: 0 for a hidden column, its normal width otherwise. DynamicResource on the header Grid and every row template picks it up at once; a StaticResource would only see the value from first load. No-op outside a running app (unit tests).</summary>
    private void ApplyMainColumnWidths()
    {
        // The narrow set follows the user and auto-empty sets, so every path that changes those lands here.
        var narrow = NarrowHiddenColumns(_mainTableWidth, id => !IsMainColumnHidden(id));
        _narrowHiddenMainColumns.Clear();
        _narrowHiddenMainColumns.UnionWith(narrow);

        if (Application.Current is not { } app)
            return;

        foreach (var (columnId, resourceKey) in MainColumnResourceKeys)
        {
            var width = IsMainColumnCollapsed(columnId) ? 0 : MainColumnDefaultWidths[columnId];
            app.Resources[resourceKey] = new GridLength(width);
        }
    }

    /// <summary>Whether the column takes no width right now: hidden by the user, empty, or squeezed out by a narrow table. The chooser uses <see cref="IsMainColumnHidden"/> instead and ignores the narrow reason.</summary>
    public bool IsMainColumnCollapsed(string columnId) =>
        IsMainColumnHidden(columnId) || _narrowHiddenMainColumns.Contains(columnId);

    /// <summary>Read once at construction; an unknown id (a removed column, a hand-edited settings.json) is dropped instead of written back. Starts from <see cref="DefaultHiddenMainColumns"/> so a saved state that predates a default-hidden column leaves it where a fresh install has it; only <see cref="TableLayoutState.ShownColumns"/> can override that.</summary>
    private void LoadMainTableLayout()
    {
        if (!_settings.Current.Ui.Tables.TryGetValue("main", out var state))
            return;

        _hiddenMainColumns.Clear();
        _hiddenMainColumns.UnionWith(DefaultHiddenMainColumns);

        foreach (var id in state.HiddenColumns)
        {
            if (MainTableColumns.Any(c => c.Id == id && c.CanHide))
                _hiddenMainColumns.Add(id);
        }

        foreach (var id in state.ShownColumns)
        {
            if (MainTableColumns.Any(c => c.Id == id && c.CanHide))
                _hiddenMainColumns.Remove(id);
        }

        _pinnedMainColumns.Clear();
        foreach (var id in state.PinnedColumns)
        {
            if (AutoHideableMainColumns.Contains(id))
                _pinnedMainColumns.Add(id);
        }

        RecomputeAutoHiddenMainColumns();

        if (!string.IsNullOrEmpty(state.SortColumn))
        {
            SortColumn = state.SortColumn;
            SortDescending = state.SortDescending;
        }

        ApplyMainColumnWidths();
        ApplySort();
        RefreshSortGlyphs();
    }

    /// <summary>Back to a fresh install's columns, after a factory reset removed the saved layout.</summary>
    private void ResetMainTableLayout()
    {
        _hiddenMainColumns.Clear();
        _hiddenMainColumns.UnionWith(DefaultHiddenMainColumns);
        _pinnedMainColumns.Clear();
        RecomputeAutoHiddenMainColumns();
        ApplyMainColumnWidths();

        // The sort is part of the layout too; otherwise LoadMainTableLayout keeps what is set and the next save writes the old sort back.
        SortColumn = "name";
        SortDescending = false;
        ApplySort();
        RefreshSortGlyphs();

        LoadMainTableLayout();
    }

    /// <summary>Written on every change and again when the window closes (MainWindow.xaml.cs, with SaveWindowPlacement).</summary>
    public void SaveMainTableLayout()
    {
        _settings.Current.Ui.Tables["main"] = new TableLayoutState
        {
            HiddenColumns = _hiddenMainColumns.Where(id => !DefaultHiddenMainColumns.Contains(id)).ToList(),
            ShownColumns = DefaultHiddenMainColumns.Where(id => !_hiddenMainColumns.Contains(id)).ToList(),
            PinnedColumns = _pinnedMainColumns.ToList(),
            SortColumn = SortColumn,
            SortDescending = SortDescending,
        };
        Persist();
    }
}
