using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;

namespace UltimateUpdater.ViewModels.Main;

// Source pills as a filter: a click shows only that source's rows, the right-click menu holds the rest.
public partial class MainViewModel
{
    /// <summary>The source whose rows are the only ones shown, null for all of them. Session only: a source switched off from its menu is a setting, this is just a view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceFilter))]
    [NotifyPropertyChangedFor(nameof(SourceFilterChipLabel))]
    private string? sourceFilter;

    public bool HasSourceFilter => SourceFilter is not null;

    /// <summary>Mirror of <see cref="HasSourceFilter"/> for the toolbar chip: it is always lit while shown, and a click on it (turning it off) removes the filter.</summary>
    public bool SourceFilterChipOn
    {
        get => HasSourceFilter;
        set
        {
            if (!value)
                SourceFilter = null;
        }
    }

    /// <summary>"Source: winget", read live so a language switch re-raises it.</summary>
    public string SourceFilterChipLabel =>
        SourceFilter is { } id ? string.Format(Loc["FilterChipSource"], SourceNames.Display(id)) : string.Empty;

    partial void OnSourceFilterChanged(string? value)
    {
        OnPropertyChanged(nameof(SourceFilterChipOn));
        foreach (var pill in ProviderStatuses)
            pill.IsFilterActive = IsSourceFilterFor(pill.SourceId);

        ApplyFilter();
        RefreshHeader();
    }

    private bool IsSourceFilterFor(string sourceId) =>
        SourceFilter is { } active && string.Equals(active, sourceId, StringComparison.OrdinalIgnoreCase);

    /// <summary>A pill click: show only that source, or clear the filter when it is already the one shown. Never touches the source's on/off setting.</summary>
    [RelayCommand]
    private void FilterBySource(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return;

        SourceFilter = IsSourceFilterFor(sourceId) ? null : sourceId;
    }

    /// <summary>The pill menu's "Check again": runs only that source, never while a scan or an install is going (the same moments the scan button stands down), and never for a source that is switched off.</summary>
    [RelayCommand(CanExecute = nameof(CanRescanSource))]
    private Task RescanSource(string? sourceId) =>
        string.IsNullOrWhiteSpace(sourceId)
            ? Task.CompletedTask
            : Background.Run(RescanSingleSourceAsync(sourceId), _logging, "rescan from pill");

    private bool CanRescanSource(string? sourceId) =>
        !IsScanning && !IsInstalling
        && !string.IsNullOrWhiteSpace(sourceId) && IsSourceEnabled(sourceId) && _sources.Any(s => s.Id == sourceId);

    /// <summary>Re-evaluates the pill menu's "Check again" after a scan, an install or a source switch changed what it may do.</summary>
    private void RefreshRescanAvailability() => RescanSourceCommand.NotifyCanExecuteChanged();
}
