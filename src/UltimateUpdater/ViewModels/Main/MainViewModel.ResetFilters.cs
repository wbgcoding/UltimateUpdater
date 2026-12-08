using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Main;

/// <summary>The empty state's "Reset filters": one click back from a table a filter emptied.</summary>
public partial class MainViewModel
{
    /// <summary>Whether any filter that "Reset filters" lifts is on: the search text, the source pill filter, the critical-only and keeps-failing chips, or the hidden manual category.</summary>
    public bool HasResettableFilter =>
        !string.IsNullOrEmpty(SearchQuery) || SourceFilter is not null || ShowOnlyCritical
        || ShowOnlyPersistentFailures || HideManual;

    /// <summary>The empty state offers the reset only when a filter it can lift is what emptied the table; an empty machine or a table of only ignored rows has nothing to reset.</summary>
    public bool ShowResetFilters => IsFilterHidingEverything && HasResettableFilter;

    /// <summary>Clears the search, the source filter, critical-only and keeps-failing, and shows the manual category again (its default). "Show ignored" stays as the user left it: it only ever adds rows, so it never is the reason for an empty table. The manual switch is saved the moment it is flipped, so its saved state is the one in use and the default is the only value to go back to.</summary>
    [RelayCommand]
    private void ResetFilters()
    {
        SearchQuery = string.Empty;
        SourceFilter = null;
        ShowOnlyCritical = false;
        ShowOnlyPersistentFailures = false;
        HideManual = false;
        RefreshFilteredState();
    }
}
