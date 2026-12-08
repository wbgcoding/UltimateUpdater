using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Main;

/// <summary>How the table is grouped: by kind of update (the default) or by the source that found it. The choice is remembered, and each mode keeps its own collapsed groups.</summary>
public partial class MainViewModel
{
    /// <summary>The stored values of <see cref="GroupBy"/>.</summary>
    public const string GroupByCategoryValue = "category";
    public const string GroupBySourceValue = "source";

    /// <summary>"category" or "source"; anything else read from the settings file counts as "category".</summary>
    [ObservableProperty]
    private string groupBy = GroupByCategoryValue;

    public bool IsGroupedByCategory => GroupBy != GroupBySourceValue;

    public bool IsGroupedBySource => GroupBy == GroupBySourceValue;

    /// <summary>The toggle in the table header: switches the grouping and remembers the choice.</summary>
    [RelayCommand]
    private void SetGroupBy(string? mode) =>
        GroupBy = mode == GroupBySourceValue ? GroupBySourceValue : GroupByCategoryValue;

    partial void OnGroupByChanged(string value)
    {
        OnPropertyChanged(nameof(IsGroupedByCategory));
        OnPropertyChanged(nameof(IsGroupedBySource));
        _settings.Current.Ui.GroupBy = value;
        Persist();
        using (UpdatesView.DeferRefresh())
        {
            ApplyGrouping();
            // The sort's first key is the group's own, so the groups stay contiguous.
            ApplySort();
        }
    }

    /// <summary>Reads the stored choice; a value this build does not know falls back to "category".</summary>
    private static string NormalizeGroupBy(string? stored) =>
        stored == GroupBySourceValue ? GroupBySourceValue : GroupByCategoryValue;

    /// <summary>Groups by the translated category text, or by the source's display name. A group keeps the name it was created with, so a language switch rebuilds the description.</summary>
    private void ApplyGrouping()
    {
        using (UpdatesView.DeferRefresh())
        {
            UpdatesView.GroupDescriptions.Clear();
            UpdatesView.GroupDescriptions.Add(new PropertyGroupDescription(
                IsGroupedBySource ? nameof(UpdateRowViewModel.SourceDisplay) : nameof(UpdateRowViewModel.CategoryDisplay)));
        }
    }

    /// <summary>The sort key that comes first in the view: the group's own, so rows of one group sit together.</summary>
    private string GroupSortKey =>
        IsGroupedBySource ? nameof(UpdateRowViewModel.SourceDisplay) : nameof(UpdateRowViewModel.CategoryOrder);

    /// <summary>Which category groups the user collapsed, keyed by <see cref="UpdateRowViewModel.CategoryKey"/>, never the translated name. Also holds the row sub-lists (Steam's games).</summary>
    private readonly HashSet<string> _collapsedGroups = new();

    /// <summary>The source groups the user collapsed, keyed by source id; the by-kind groups keep their own set.</summary>
    private readonly HashSet<string> _collapsedSourceGroups = new();

    private HashSet<string> CollapsedForMode => IsGroupedBySource ? _collapsedSourceGroups : _collapsedGroups;

    /// <summary>The language-independent identity of a group in the current mode (the first row answers for the whole group), so collapsed state survives a language switch.</summary>
    public string? StableGroupKey(CollectionViewGroup group) =>
        group.Items.Count > 0 && group.Items[0] is UpdateRowViewModel row
            ? (IsGroupedBySource ? row.Item.SourceId : row.CategoryKey)
            : group.Name as string;

    public bool IsGroupExpanded(string? groupName) =>
        string.IsNullOrEmpty(groupName) || !CollapsedForMode.Contains(groupName);

    public void SetGroupExpanded(string? groupName, bool expanded) => SetExpanded(CollapsedForMode, groupName, expanded);

    private static void SetExpanded(HashSet<string> collapsed, string? key, bool expanded)
    {
        if (string.IsNullOrEmpty(key))
            return;

        if (expanded)
            collapsed.Remove(key);
        else
            collapsed.Add(key);
    }

    /// <summary>A row's sub-list collapses independent of the grouping mode.</summary>
    internal bool IsSubListOpen(string key) => !_collapsedGroups.Contains(key);

    internal void SetSubListOpen(string key, bool expanded) => SetExpanded(_collapsedGroups, key, expanded);
}
