using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UltimateUpdater.ViewModels.Startup;

/// <summary>The window's tabs, in display order.</summary>
public enum StartupTab
{
    Apps,
    Services,
    Tasks,
}

/// <summary>
/// One tab of the Startup window: its rows as the search and the system filter leave them. It loads on its first show
/// (a spinner meanwhile) and keeps the last list in memory for the session.
/// </summary>
public sealed partial class StartupSectionViewModel : ObservableObject
{
    internal StartupSectionViewModel(StartupTab kind, string titleKey, string settingsName)
    {
        Kind = kind;
        TitleKey = titleKey;
        SettingsName = settingsName;
    }

    public StartupTab Kind { get; }

    public string TitleKey { get; }

    /// <summary>The value saved as the last tab ("apps", "services", "tasks").</summary>
    internal string SettingsName { get; }

    public string Title => LocalizationService.Instance[TitleKey];

    /// <summary>The rows shown now: searched, filtered and sorted by the owner.</summary>
    public ObservableCollection<StartupRowViewModel> Rows { get; } = [];

    /// <summary>Every row read for this tab, before search and filter.</summary>
    internal List<StartupRowViewModel> All { get; } = [];

    public bool HasRows => Rows.Count > 0;

    public int TotalCount => All.Count;

    public string Header => HasLoaded ? $"{Title} ({Rows.Count})" : Title;

    /// <summary>What a screen reader announces for the tab item.</summary>
    public override string ToString() => Header;

    /// <summary>True for the tab on show. Set through the owner's <see cref="StartupViewModel.ActiveSection"/>; the tab's radio button writes it too.</summary>
    [ObservableProperty]
    private bool isActive;

    /// <summary>Raised when the user picks this tab (its radio button set <see cref="IsActive"/>).</summary>
    internal Action<StartupSectionViewModel>? Activated { get; set; }

    partial void OnIsActiveChanged(bool value)
    {
        if (value)
            Activated?.Invoke(this);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEmptyText), nameof(EmptyText))]
    private bool isLoading;

    /// <summary>The first read ended with a list (possibly an empty one).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEmptyText), nameof(EmptyText), nameof(Header))]
    private bool hasLoaded;

    /// <summary>The line shown when the read failed; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowsEmptyText), nameof(EmptyText))]
    private string loadError = string.Empty;

    public bool HasError => LoadError.Length > 0;

    /// <summary>Tasks the read could not open without administrator rights (tasks tab only).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreadable), nameof(UnreadableText))]
    private int unreadableCount;

    public bool HasUnreadable => UnreadableCount > 0;

    public string UnreadableText => string.Format(
        System.Globalization.CultureInfo.CurrentCulture, LocalizationService.Instance["StartupUnreadableTasks"], UnreadableCount);

    /// <summary>System entries the filter keeps out of this tab (those the search still matches).</summary>
    [ObservableProperty]
    private int hiddenCount;

    /// <summary>What the search currently asks for; the owner sets it so the empty text can tell "nothing here" from "nothing found".</summary>
    internal string Query { get; set; } = string.Empty;

    public bool ShowsEmptyText => HasLoaded && !IsLoading && !HasError && Rows.Count == 0;

    public string EmptyText => Query.Length > 0 || Kind != StartupTab.Apps
        ? LocalizationService.Instance["StartupEmptyFiltered"]
        : LocalizationService.Instance["StartupEmptyApps"];

    /// <summary>
    /// Brings the shown rows to the given list by removing, moving and inserting only what differs, so the rows that stay
    /// keep their place (and the table its scroll position) while a fresh read is merged in.
    /// </summary>
    internal void Replace(IReadOnlyList<StartupRowViewModel> target)
    {
        var keep = new HashSet<StartupRowViewModel>(target, ReferenceEqualityComparer.Instance);
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(Rows[i]))
                Rows.RemoveAt(i);
        }

        for (var i = 0; i < target.Count; i++)
        {
            if (i < Rows.Count && ReferenceEquals(Rows[i], target[i]))
                continue;

            var at = Rows.IndexOf(target[i]);
            if (at > i)
                Rows.Move(at, i);
            else
                Rows.Insert(i, target[i]);
        }

        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ShowsEmptyText));
        OnPropertyChanged(nameof(EmptyText));
    }

    public void RefreshText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(UnreadableText));
        foreach (var row in All)
            row.RefreshText();
    }
}
