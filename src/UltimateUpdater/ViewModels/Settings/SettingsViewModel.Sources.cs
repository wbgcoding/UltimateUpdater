using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.ViewModels.Settings;

// The per-source switches: the list, its search and show-all filter, and the master toggle.
public partial class SettingsViewModel : ObservableObject
{
    /// <summary>One switch per source. Absent from settings means on, so a source added by a later version starts enabled.</summary>
    public IReadOnlyList<SourceToggle> SourceToggles { get; }

    /// <summary>Filtered view over <see cref="SourceToggles"/> for the search box. A live view rather than a second collection, so toggling a source does not fight the filter for which list is the truth; "all sources" still walks the unfiltered list.</summary>
    public ICollectionView SourceToggleView { get; }

    [ObservableProperty]
    private string sourceSearchText = string.Empty;

    partial void OnSourceSearchTextChanged(string value)
    {
        SourceToggleView.Refresh();
        OnPropertyChanged(nameof(HasNoSourceMatches));
    }

    /// <summary>Shown only while a search narrows the chips to nothing, so an empty result reads as "no match".</summary>
    public bool HasNoSourceMatches => !string.IsNullOrWhiteSpace(SourceSearchText) && SourceToggleView.IsEmpty;

    private bool FilterSourceToggle(object candidate)
    {
        if (candidate is not SourceToggle toggle)
            return true;

        // A source with no tool on this machine stays out of the way until "show all" is on.
        if (!ShowAllSources && toggle.IsNotInstalled)
            return false;

        return string.IsNullOrWhiteSpace(SourceSearchText)
            || toggle.Display.Contains(SourceSearchText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Off by default, so a fresh window does not lead with tools that are not on this machine. Not settings-backed: it is the app's own judgement of a default look, like <see cref="CleanupViewModel.ShowAllCategories"/>.</summary>
    [ObservableProperty]
    private bool showAllSources;

    partial void OnShowAllSourcesChanged(bool value)
    {
        SourceToggleView.Refresh();
        OnPropertyChanged(nameof(HasNoSourceMatches));
    }

    /// <summary>How many entries <see cref="ShowAllSources"/> is currently holding back.</summary>
    public int HiddenSourceCount => SourceToggles.Count(t => t.IsNotInstalled);

    public bool HasHiddenSources => HiddenSourceCount > 0;

    public string ShowAllSourcesText => string.Format(Loc["SettingsShowAllSources"], HiddenSourceCount);

    /// <summary>Tri-state for the "all sources" checkbox: every source on, none, or a mix (null). Bound one-way; the click runs <see cref="ToggleAllSources"/>.</summary>
    public bool? AllSourcesEnabled
    {
        get
        {
            if (SourceToggles.Count == 0)
                return false;

            var on = SourceToggles.Count(t => t.IsEnabled);
            return on == 0 ? false : on == SourceToggles.Count ? true : null;
        }
    }

    /// <summary>Turns every source on, or (when they are all already on) off.</summary>
    [RelayCommand]
    private void ToggleAllSources()
    {
        var turnOn = AllSourcesEnabled != true;
        foreach (var toggle in SourceToggles)
            toggle.IsEnabled = turnOn;

        OnPropertyChanged(nameof(AllSourcesEnabled));
    }
}
