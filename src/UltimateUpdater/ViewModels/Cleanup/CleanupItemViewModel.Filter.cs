using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.ViewModels.Cleanup;

// What the window's search box and its two chips do to one row: whether it shows, and which of its detail rows show.
public sealed partial class CleanupItemViewModel : ObservableObject
{
    /// <summary>False while the search or a chip hides this row. A hidden row stays ticked but is left out of every figure, the confirmation and the run (see <see cref="CleanupViewModel.IsInRunScope"/>).</summary>
    [ObservableProperty]
    private bool isVisibleUnderFilter = true;

    /// <summary>The row's own words: its title and its description.</summary>
    internal bool TextMatches(string query) => UpdateFilter.MatchesQuery(query, Title, Description);

    /// <summary>A detail row's name or its folder path.</summary>
    internal static bool EntryMatches(string query, CleanupEntryViewModel entry) =>
        UpdateFilter.MatchesQuery(query, entry.DisplayName, entry.PathText);

    internal bool AnyEntryMatches(string query) => Entries.Any(entry => EntryMatches(query, entry));

    /// <summary>Narrows the detail list to the rows that match the search, or shows all of them again for a null query.</summary>
    internal void FilterEntries(string? query) =>
        EntriesView.Filter = query is null ? null : entry => entry is CleanupEntryViewModel row && EntryMatches(query, row);
}
