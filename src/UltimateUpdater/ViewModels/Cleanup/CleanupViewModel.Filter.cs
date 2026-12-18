using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>
/// The search box and the two chips above the list. A filter only narrows what the list shows, and what is shown is the scope of the
/// run: a ticked row the filter hides is not cleaned, not counted in any figure and not named in the confirmation. The scope hint
/// beside the Clean button says so while that happens. Typing is debounced by the box's binding, not here.
/// </summary>
public partial class CleanupViewModel
{
    /// <summary>What the user typed; matched loosely against each area's title and description and its detail rows' names and folders.</summary>
    [ObservableProperty]
    private string searchText = string.Empty;

    /// <summary>Only the ticked areas.</summary>
    [ObservableProperty]
    private bool onlyTicked;

    /// <summary>Only areas that have something to clean, or are still being measured.</summary>
    [ObservableProperty]
    private bool onlyFound;

    /// <summary>The group sections as they were before the search opened the ones with matches; given back when the search is cleared.</summary>
    private Dictionary<CleanupGroupKey, bool>? _expansionBeforeSearch;

    /// <summary>Rows whose detail list the search opened because a detail row matched; closed again when it no longer does.</summary>
    private readonly HashSet<CleanupItemViewModel> _detailsOpenedBySearch = [];

    private string SearchQuery => SearchText.Trim();

    /// <summary>True while the search text or a chip narrows the list.</summary>
    public bool IsFilterActive => SearchQuery.Length > 0 || OnlyTicked || OnlyFound;

    /// <summary>Whether a run started now would clean this row: ticked and not hidden by the filter. Every figure, the confirmation and the run snapshot read this one rule.</summary>
    internal static bool IsInRunScope(CleanupItemViewModel item) => item.IsSelected && item.IsVisibleUnderFilter && !item.IsOutOfRunScopeByEntryFilter;

    /// <summary>A ticked row the filter hides: the reason for the hint beside the Clean button.</summary>
    public bool HasHiddenTickedRows => IsFilterActive && Items.Any(i => i.IsSelected && (!i.IsVisibleUnderFilter || i.IsOutOfRunScopeByEntryFilter));

    /// <summary>The filter leaves no area on screen.</summary>
    public bool ShowsNoFilterMatch => IsFilterActive && Items.Count > 0 && Items.All(i => !i.IsVisibleUnderFilter);

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnOnlyTickedChanged(bool value) => ApplyFilter();

    partial void OnOnlyFoundChanged(bool value) => ApplyFilter();

    /// <summary>Clears the search text and both chips.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearFilter()
    {
        SearchText = string.Empty;
        OnlyTicked = false;
        OnlyFound = false;
    }

    private void ApplyFilter()
    {
        ApplyFilterToRows(openMatchingSections: true);
        RaiseTotals();
    }

    /// <summary>Re-reads which rows and detail rows show. Called on every filter change and, while a filter is on, whenever a figure moves (a tick, a finished measurement); only the former opens the sections with a match, so a section the user closes during the search stays closed.</summary>
    private void ApplyFilterToRows(bool openMatchingSections)
    {
        var query = SearchQuery;
        foreach (var item in Items)
        {
            var rowMatches = query.Length == 0 || item.TextMatches(query);
            var entriesMatch = query.Length > 0 && !rowMatches && item.AnyEntryMatches(query);
            item.IsVisibleUnderFilter = (rowMatches || entriesMatch)
                && (!OnlyTicked || item.IsSelected)
                && (!OnlyFound || !item.ShowsNothingFound);

            // The row matched through its detail rows only: show just those, with the list open.
            item.FilterEntries(entriesMatch ? query : null);
            if (entriesMatch && item.IsVisibleUnderFilter)
            {
                if (!item.IsDetailsExpanded)
                {
                    item.IsDetailsExpanded = true;
                    _detailsOpenedBySearch.Add(item);
                }
            }
            else if (_detailsOpenedBySearch.Remove(item))
            {
                item.IsDetailsExpanded = false;
            }
        }

        foreach (var group in Groups)
            group.RefreshFilter(IsFilterActive);

        if (openMatchingSections)
            ApplySearchExpansion(query);

        OnPropertyChanged(nameof(IsFilterActive));
        OnPropertyChanged(nameof(HasHiddenTickedRows));
        OnPropertyChanged(nameof(ShowsNoFilterMatch));
        OnPropertyChanged(nameof(AnyGroupCollapsed));
    }

    /// <summary>While text is typed the sections with a match open, so the matches are in sight; clearing the text gives every section back as it was. Not saved: it is the search's doing, not the user's choice.</summary>
    private void ApplySearchExpansion(string query)
    {
        if (query.Length == 0)
        {
            if (_expansionBeforeSearch is not { } before)
                return;

            _applyingExpansion = true;
            try
            {
                foreach (var group in Groups)
                {
                    if (before.TryGetValue(group.Key, out var wasOpen))
                        group.IsExpanded = wasOpen;
                }
            }
            finally
            {
                _applyingExpansion = false;
            }

            _expansionBeforeSearch = null;
            return;
        }

        _expansionBeforeSearch ??= Groups.ToDictionary(g => g.Key, g => g.IsExpanded);
        _applyingExpansion = true;
        try
        {
            foreach (var group in Groups.Where(g => g.IsVisibleUnderFilter))
                group.IsExpanded = true;
        }
        finally
        {
            _applyingExpansion = false;
        }
    }
}
