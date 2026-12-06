using System.Globalization;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// The system entries (drivers and Windows updates): hidden until the filter menu's switch is on, so the table starts
/// with the programs a user thinks of. A ticked row or a row of a run is never hidden.
/// </summary>
public sealed partial class UninstallerViewModel
{
    /// <summary>Shows the drivers and Windows updates tabs. Off by default; kept in the settings.</summary>
    public bool ShowSystemEntries
    {
        get => Filter.ShowSystemEntries;
        set
        {
            if (Filter.ShowSystemEntries != value)
                ApplyFilter(Filter with { ShowSystemEntries = value });
        }
    }

    /// <summary>The switch's label: with the number of system entries it keeps out while off, plain when none are hidden.</summary>
    public string ShowSystemEntriesText
    {
        get
        {
            var hidden = HiddenSystemEntryCount;
            return hidden > 0
                ? string.Format(CultureInfo.CurrentCulture, Loc["UninstallerShowSystemEntries"], hidden)
                : Loc["UninstallerShowSystemEntriesOn"];
        }
    }

    /// <summary>System entries the switch keeps out of the tables right now.</summary>
    private int HiddenSystemEntryCount => Filter.ShowSystemEntries
        ? 0
        : Sections.Where(section => section.IsSystemSection).Sum(section => section.TotalCount - section.Rows.Count);

    private bool IsSystemHidden(UninstallRowViewModel row) =>
        !Filter.ShowSystemEntries && SectionOf(row) is UninstallSection.Drivers or UninstallSection.Updates;

    /// <summary>Rows of a hidden system tab that match the search and every other filter; counted only while a search is typed.</summary>
    private int CountHiddenSystemMatches(UninstallSectionViewModel section, List<UninstallRowViewModel> matching, string query, DateOnly today) =>
        query.Length == 0 || !section.IsSystemSection || Filter.ShowSystemEntries
            ? 0
            : matching.Count(row => SectionOf(row) == section.Kind
                                    && row.State == UninstallRowState.Idle && !row.IsSelected && !HiddenByFilters(row, today));
}
