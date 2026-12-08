using System.ComponentModel;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// The order of this row's detail list, set for every row at once by the window's sort menu.
public sealed partial class CleanupItemViewModel
{
    /// <summary>Orders <see cref="EntriesView"/>; a recycle bin's per-drive groups keep their own order, the rows sort inside them. Size is largest first, age is oldest first, ties keep the scan's order.</summary>
    internal void ApplyDetailSort(CleanupSortMode mode)
    {
        using (EntriesView.DeferRefresh())
        {
            EntriesView.SortDescriptions.Clear();
            switch (mode)
            {
                case CleanupSortMode.SizeDescending:
                    EntriesView.SortDescriptions.Add(new SortDescription($"{nameof(CleanupEntryViewModel.Model)}.{nameof(CleanupEntry.Bytes)}", ListSortDirection.Descending));
                    break;
                case CleanupSortMode.Name:
                    EntriesView.SortDescriptions.Add(new SortDescription(nameof(CleanupEntryViewModel.DisplayName), ListSortDirection.Ascending));
                    break;
                case CleanupSortMode.AgeOldestFirst:
                    EntriesView.SortDescriptions.Add(new SortDescription($"{nameof(CleanupEntryViewModel.Model)}.{nameof(CleanupEntry.OldestWriteTime)}", ListSortDirection.Ascending));
                    break;
            }
        }
    }
}
