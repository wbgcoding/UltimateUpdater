using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Cleanup;

// Rows that need administrator rights are not measured on open: the window stays free of a UAC prompt until the user asks.
public partial class CleanupViewModel
{
    /// <summary>The row's "Measure with admin rights" link: asks for the rights (once, and not at all when a helper runs) and measures that row only.</summary>
    [RelayCommand(CanExecute = nameof(CanRescan))]
    private Task MeasureWithAdminAsync(CleanupItemViewModel? item) =>
        item is not null && Items.Contains(item) ? StartSubsetScanAsync([item]) : Task.CompletedTask;

    /// <summary>A ticked row that needs rights has no figure yet, so every total of the window leaves it out.</summary>
    public bool ShowsTotalsIncomplete => Items.Any(i => IsInRunScope(i) && i.IsAdminUnmeasured);

    /// <summary>Measures, before a clean, the ticked admin rows that still have no figure. Runs after the helper is available, so it never asks again; a missing helper leaves them as they are.</summary>
    private async Task MeasureUnmeasuredAdminRowsAsync(IReadOnlyCollection<CleanupItemViewModel> selected)
    {
        if (!HelperUsable || ElevationService.IsElevated)
            return;

        var rows = selected.Where(i => i.IsAdminUnmeasured && i.Target.NeedsElevation).ToList();
        if (rows.Count == 0)
            return;

        await StartScanTrackedAsync(ScanMode.Subset, rows);
    }
}
