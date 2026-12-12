using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;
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

    /// <summary>The search the detail list is narrowed to, null while every detail row shows.</summary>
    private string? _entryQuery;

    /// <summary>
    /// True while the search narrows this row to some of its detail rows but a run cannot honour that: a Disk Cleanup row cleans all
    /// its parts (they are not selectable), and a row past the entry cap keeps the rows it left out of the list (they are cleaned too),
    /// so no exclusion can name them. Such a row is left out of the run, every figure and the confirmation, like a hidden card, rather
    /// than cleaning what the search hid. The recycle bin and the old .NET versions run on the listed, ticked rows only, so they are fine.
    /// </summary>
    internal bool IsOutOfRunScopeByEntryFilter =>
        _entryQuery is not null && (!EntriesSelectable || (_omittedEntryCount > 0 && ConfirmedEntryPathsForRun is null));

    /// <summary>True for a detail row the search hides. Such a row keeps its tick but is left out of this row's figures, the confirmation and the run, like a hidden card (see <see cref="CleanupViewModel.IsInRunScope"/>).</summary>
    internal bool IsEntryHiddenByFilter(CleanupEntryViewModel entry) =>
        _entryQuery is { } query && !EntryMatches(query, entry);

    /// <summary>The bytes and files of the ticked detail rows the search hides: they come off <see cref="SelectedEntryBytes"/> and <see cref="SelectedEntryFiles"/>.</summary>
    private (long Bytes, int Files) HiddenTickedEntryFigures()
    {
        if (_entryQuery is null || Entries.Count == 0)
            return (0, 0);

        long bytes = 0;
        var files = 0;
        foreach (var entry in Entries)
        {
            if (!entry.IsSelected || !IsEntryHiddenByFilter(entry))
                continue;

            bytes += entry.Model.Bytes;
            files += entry.Model.Files;
        }

        return (bytes, files);
    }

    /// <summary>
    /// What the per-drive "and N more" items add to the figures although a run will not touch them: on a recycle-bin drive where a
    /// listed row is unticked or hidden by the search, the run is limited to the listed, visible, ticked rows (see
    /// <see cref="CleanupService.PlanRecycleBinEmpty"/>), so the items the list left out of that drive stay in the bin. The same
    /// rule picks the drive note ("not cleaned"), see <see cref="DriveKeepsOmittedItems"/>.
    /// </summary>
    private (long Bytes, int Files) OmittedHeldBack()
    {
        if (!GroupsByDrive)
            return (0, 0);

        long bytes = 0;
        var files = 0;
        foreach (var drive in _recycleBinDrives)
        {
            if (drive.OmittedCount <= 0 || !DriveKeepsOmittedItems(drive))
                continue;

            bytes += drive.OmittedBytes;
            files += drive.OmittedCount;
        }

        return (bytes, files);
    }

    /// <summary>True when a listed row of the drive is unticked or hidden by the search: a run then cleans the listed, ticked, visible rows only and leaves the drive's omitted items alone.</summary>
    private bool DriveKeepsOmittedItems(RecycleBinDriveSummary drive) =>
        Entries.Any(e => string.Equals(e.DriveLabel, drive.Label, StringComparison.Ordinal) && (!e.IsSelected || IsEntryHiddenByFilter(e)));

    /// <summary>The ticks or the search changed what a run cleans: the selected figures and the per-drive notes are read again together, since both follow the same rule.</summary>
    private void RefreshEntryFiguresAndDriveNotes()
    {
        RaiseSelectedEntryFigures();
        ApplyDriveNotes();
    }

    /// <summary>Narrows the detail list to the rows that match the search, or shows all of them again for a null query. What a run would clean follows: the figures drop the hidden ticked rows.</summary>
    internal void FilterEntries(string? query)
    {
        var changed = !string.Equals(_entryQuery, query, StringComparison.Ordinal);
        _entryQuery = query;
        EntriesView.Filter = query is null ? null : entry => entry is CleanupEntryViewModel row && EntryMatches(query, row);
        if (changed)
            RefreshEntryFiguresAndDriveNotes();
    }
}
