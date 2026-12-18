using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>
/// Which sections of the list are open. The set is remembered between windows (<see cref="Models.Settings.AppSettings.CleanupExpandedGroups"/>),
/// so a user who works in two sections finds them open again; one toolbar toggle (and Ctrl+Plus / Ctrl+Minus) opens or closes every visible section at once.
/// </summary>
public partial class CleanupViewModel
{
    /// <summary>Set while the view model itself opens or closes sections (restoring the saved set, the toolbar commands): those changes are written once afterwards, not per section.</summary>
    private bool _applyingExpansion;

    /// <summary>Sections the user opened in this window (by click or expand all): a finished scan never closes these again, however empty they turn out.</summary>
    private readonly HashSet<CleanupGroupKey> _openedByUser = [];

    /// <summary>Opens the sections saved by the last window and starts watching them. Called once the groups exist, before the first scan.</summary>
    private void InitializeExpansion()
    {
        _applyingExpansion = true;
        try
        {
            var saved = _settings.Current.CleanupExpandedGroups;
            foreach (var group in Groups)
                group.IsExpanded = saved.Contains(group.Key.ToString(), StringComparer.Ordinal);
        }
        finally
        {
            _applyingExpansion = false;
        }

        foreach (var group in Groups)
            group.PropertyChanged += OnGroupPropertyChanged;
    }

    private void OnGroupPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanupGroupViewModel.IsExpanded))
            OnPropertyChanged(nameof(AnyGroupCollapsed));

        if (e.PropertyName != nameof(CleanupGroupViewModel.IsExpanded) || _applyingExpansion || sender is not CleanupGroupViewModel group)
            return;

        if (group.IsExpanded)
            _openedByUser.Add(group.Key);
        else
            _openedByUser.Remove(group.Key);

        if (_expansionBeforeSearch is { } before)
            before[group.Key] = group.IsExpanded;

        SaveExpandedGroups();
    }

    /// <summary>True when the section shows in the list: at least one member is on screen (the converter behind the section's visibility asks the same).</summary>
    private bool IsGroupOnScreen(CleanupGroupViewModel group) =>
        group.IsVisibleUnderFilter && (group.KeepsWhenEmpty || group.Items.Any(i => i.Target.DefaultVisible || ShowAllCategories));

    /// <summary>True while a section on screen is closed: the toolbar toggle then offers "expand all", else "collapse all".</summary>
    public bool AnyGroupCollapsed => Groups.Any(g => IsGroupOnScreen(g) && !g.IsExpanded);

    /// <summary>The toolbar toggle: opens every section on screen while one is closed, else closes them all.</summary>
    [RelayCommand]
    private void ToggleAllGroups() => SetAllGroupsExpanded(AnyGroupCollapsed);

    [RelayCommand]
    private void ExpandAll() => SetAllGroupsExpanded(true);

    [RelayCommand]
    private void CollapseAll() => SetAllGroupsExpanded(false);

    private void SetAllGroupsExpanded(bool expanded)
    {
        _applyingExpansion = true;
        try
        {
            foreach (var group in Groups.Where(IsGroupOnScreen))
            {
                group.IsExpanded = expanded;
                if (_expansionBeforeSearch is { } before)
                    before[group.Key] = expanded;

                if (expanded)
                    _openedByUser.Add(group.Key);
                else
                    _openedByUser.Remove(group.Key);
            }
        }
        finally
        {
            _applyingExpansion = false;
        }

        OnPropertyChanged(nameof(AnyGroupCollapsed));
        SaveExpandedGroups();
    }

    /// <summary>
    /// After a scan: closes every open section in which the scan found nothing, so the list leads with what there is to clean. A section
    /// stays as it is while any of its rows is still measuring, needs admin rights nobody has granted (its figure is unknown, not zero),
    /// has no size to report, or was opened by the user in this window. The change is automatic, so it is not written to the settings.
    /// </summary>
    private void CollapseEmptyGroups()
    {
        _applyingExpansion = true;
        try
        {
            foreach (var group in Groups)
            {
                if (!group.IsExpanded || _openedByUser.Contains(group.Key) || _expansionBeforeSearch is not null)
                    continue;

                var shown = group.Items.Where(i => i.Target.DefaultVisible || ShowAllCategories).ToList();
                if (shown.Count > 0 && shown.All(i => i.ShowsNothingFound && !WillSkipForMissingAdmin(i) && !_prescanSkipped.Contains(i)))
                    group.IsExpanded = false;
            }
        }
        finally
        {
            _applyingExpansion = false;
        }

        OnPropertyChanged(nameof(AnyGroupCollapsed));
    }

    /// <summary>Writes the open sections as their key names, in list order, deferred so a burst of clicks costs one write.</summary>
    private void SaveExpandedGroups()
    {
        var open = Groups.Where(g => _expansionBeforeSearch is { } before ? before.GetValueOrDefault(g.Key) : g.IsExpanded).Select(g => g.Key.ToString()).ToList();
        var saved = _settings.Current.CleanupExpandedGroups;
        if (saved.SequenceEqual(open, StringComparer.Ordinal))
            return;

        saved.Clear();
        saved.AddRange(open);
        _settings.SaveDeferred();
    }
}
