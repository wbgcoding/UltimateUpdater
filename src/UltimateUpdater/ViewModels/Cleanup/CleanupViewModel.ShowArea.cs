using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Cleanup;

// A click on one of the "largest areas" rows beside the ring: the list opens up to that area and the window scrolls to it.
public partial class CleanupViewModel
{
    /// <summary>Raised after <see cref="ShowAreaCommand"/> opened the area's section and details; the window brings the row into view. The argument is the target id.</summary>
    public event EventHandler<string>? ScrollToItemRequested;

    /// <summary>A theme switch: every browser tile re-reads the brand brushes it resolved by hand.</summary>
    public void RefreshThemeBrushes()
    {
        foreach (var group in Groups)
            group.RefreshThemeBrushes();
    }

    /// <summary>Opens the section and the detail list of the area with this target id, then asks the window to scroll to it. An area the list hides by default is revealed first.</summary>
    [RelayCommand]
    private void ShowArea(string? targetId)
    {
        var item = Items.FirstOrDefault(i => i.Target.Id == targetId);
        var group = item is null ? null : Groups.FirstOrDefault(g => g.Items.Contains(item));
        if (item is null || group is null)
            return;

        if (!item.Target.DefaultVisible)
            ShowAllCategories = true;

        group.IsExpanded = true;
        if (group.TileOf(item) is { } tile)
            tile.IsExpanded = true;

        item.IsDetailsExpanded = true;
        ScrollToItemRequested?.Invoke(this, item.Target.Id);
    }
}
