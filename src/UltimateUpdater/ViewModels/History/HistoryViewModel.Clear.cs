using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.History;

public partial class HistoryViewModel
{
    /// <summary>Null for a view model built over a plain entry list (tests); then there is nothing to clear on disk.</summary>
    private readonly HistoryService? _history;

    /// <summary>The rows a "Clear history" would drop (see <see cref="HistoryService.EntriesKeptOnClear"/>).</summary>
    private List<HistoryRowViewModel> RowsRemovedByClear()
    {
        var kept = HistoryService.EntriesKeptOnClear(Entries.Select(row => row.Entry).ToList(), DateTime.Now);
        return Entries.Where(row => !kept.Contains(row.Entry)).ToList();
    }

    /// <summary>The "Clear history" button is enabled while at least one listed entry would go.</summary>
    public bool CanClearUpdates => _history is not null && RowsRemovedByClear().Count > 0;

    /// <summary>The confirmation lives in HistoryWindow's code-behind (the window owns the dialog, the view model the action). The file is rewritten first; the list changes only when that worked.</summary>
    [RelayCommand(CanExecute = nameof(CanClearUpdates))]
    private void ClearUpdates()
    {
        if (_history is null)
            return;

        // Decided before the file changes: the rows the clear drops are the ones the same rule drops on disk.
        var removed = RowsRemovedByClear();
        if (!_history.ClearUpdates())
            return;

        foreach (var row in removed)
            Entries.Remove(row);

        // The runs were built over the old list; a run that lost rows would show a wrong count.
        Runs = BuildRuns(Entries);
        ApplyGrouping();

        // A source button for a source with no entry left would filter to nothing.
        var present = Entries.Select(row => row.SourceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var filter in SourceFilters.Where(f => !present.Contains(f.SourceId)).ToList())
            SourceFilters.Remove(filter);

        RefreshView();
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasSourceFilters));
        OnPropertyChanged(nameof(CanClearUpdates));
        ClearUpdatesCommand.NotifyCanExecuteChanged();
    }
}
