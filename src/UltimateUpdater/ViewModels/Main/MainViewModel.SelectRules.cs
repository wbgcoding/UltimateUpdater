using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.ViewModels.Main;

// The small menu beside the header's select-all box: selection by a rule instead of all or nothing.
public partial class MainViewModel
{
    /// <summary>Replaces the selection: the tickable rows on screen that match are ticked, every other row is unticked.</summary>
    private void SelectWhere(Func<UpdateRowViewModel, bool> matches)
    {
        var visible = VisibleRows.ToList();
        SetSelected(visible.Where(r => r.CanInstall && matches(r)), true);
        SetSelected(visible.Where(r => !(r.CanInstall && matches(r))), false);
        RefreshSelectionState();
    }

    /// <summary>Only what installs without an admin prompt (the rows without the shield).</summary>
    [RelayCommand]
    private void SelectNoAdmin() => SelectWhere(r => !r.NeedsAdmin);

    /// <summary>Only the updates marked critical.</summary>
    [RelayCommand]
    private void SelectCriticalOnly() => SelectWhere(r => r.IsCritical);

    /// <summary>Only the rows of one source; the parameter is the source id.</summary>
    [RelayCommand]
    private void SelectFromSource(string? sourceId)
    {
        if (!string.IsNullOrEmpty(sourceId))
            SelectWhere(r => string.Equals(r.SourceId, sourceId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Nothing ticked.</summary>
    [RelayCommand]
    private void SelectNone() => SelectWhere(_ => false);

    /// <summary>The sources that have a tickable row on screen, as (id, name as the pills show it), sorted by name.</summary>
    internal List<(string Id, string Name)> SourcesOnScreen() =>
        VisibleRows
            .Where(r => r.CanInstall)
            .Select(r => r.SourceId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => (Id: id, Name: SourceNames.Display(id)))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
}
