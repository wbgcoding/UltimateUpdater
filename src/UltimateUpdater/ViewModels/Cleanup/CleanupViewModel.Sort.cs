using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>The sort menu: how every open area's detail rows are ordered, and whether the areas inside a section go by size. Both are remembered in the settings.</summary>
public partial class CleanupViewModel
{
    [ObservableProperty]
    private CleanupSortMode detailSort = CleanupSortModes.Fallback;

    /// <summary>"Areas by size": the rows inside each section, largest first.</summary>
    [ObservableProperty]
    private bool sortAreasBySize;

    public bool IsSortedBySize => DetailSort == CleanupSortMode.SizeDescending;

    public bool IsSortedByName => DetailSort == CleanupSortMode.Name;

    public bool IsSortedByAge => DetailSort == CleanupSortMode.AgeOldestFirst;

    /// <summary>Reads the saved choices and orders what the catalogue holds; called once the rows exist.</summary>
    private void InitializeSort()
    {
        _applyingSort = true;
        try
        {
            DetailSort = CleanupSortModes.Parse(_settings.Current.CleanupDetailSort);
            SortAreasBySize = _settings.Current.SortAreasBySize;
        }
        finally
        {
            _applyingSort = false;
        }

        ApplySort();
    }

    private bool _applyingSort;

    partial void OnDetailSortChanged(CleanupSortMode value)
    {
        OnPropertyChanged(nameof(IsSortedBySize));
        OnPropertyChanged(nameof(IsSortedByName));
        OnPropertyChanged(nameof(IsSortedByAge));
        if (_applyingSort)
            return;

        _settings.Current.CleanupDetailSort = value.ToString();
        _settings.SaveDeferred();
        ApplySort();
    }

    partial void OnSortAreasBySizeChanged(bool value)
    {
        if (_applyingSort)
            return;

        _settings.Current.SortAreasBySize = value;
        _settings.SaveDeferred();
        ApplySort();
    }

    /// <summary>Sets the detail order the menu names; the parameter is a <see cref="CleanupSortMode"/> name.</summary>
    [RelayCommand]
    private void SortDetailsBy(string? mode)
    {
        DetailSort = CleanupSortModes.Parse(mode);

        // A click on the mode already chosen toggles the menu mark locally; re-read it so the mark stays true.
        OnPropertyChanged(nameof(IsSortedBySize));
        OnPropertyChanged(nameof(IsSortedByName));
        OnPropertyChanged(nameof(IsSortedByAge));
    }

    private void ApplySort()
    {
        foreach (var item in Items)
            item.ApplyDetailSort(DetailSort);

        foreach (var group in Groups)
            group.ApplyAreaSort(SortAreasBySize);
    }
}
