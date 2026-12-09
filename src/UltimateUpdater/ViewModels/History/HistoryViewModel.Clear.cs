using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.History;

public partial class HistoryViewModel
{
    /// <summary>Null for a view model built over a plain entry list (tests); then there is nothing to clear on disk.</summary>
    private readonly HistoryService? _history;

    /// <summary>The "Clear history" button is enabled while at least one listed entry would go (see <see cref="HistoryService.IsNeededForUndo"/>).</summary>
    public bool CanClearUpdates => _history is not null && Entries.Any(row => !row.IsNeededForUndo);

    /// <summary>The confirmation lives in HistoryWindow's code-behind (the window owns the dialog, the view model the action). The file is rewritten first; the list changes only when that worked.</summary>
    [RelayCommand(CanExecute = nameof(CanClearUpdates))]
    private void ClearUpdates()
    {
        if (_history is null || !_history.ClearUpdates())
            return;

        var removed = Entries.Where(row => !row.IsNeededForUndo).ToList();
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
