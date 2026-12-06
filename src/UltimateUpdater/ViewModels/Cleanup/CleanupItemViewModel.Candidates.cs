using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// The individually ticked findings of the leftover, driver, old Python and registry rows, and their selection figures.
public sealed partial class CleanupItemViewModel : ObservableObject
{
    /// <summary>A candidate tick changes what the run would free, so the selection-following figures are refreshed as for an entry tick.</summary>
    private void OnCandidateSelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LeftoverCandidateViewModel.IsSelected))
            return;

        RaiseSelectedEntryFigures();
        _onSelectionChanged();
    }

    private void RaiseSelectedEntryFigures()
    {
        OnPropertyChanged(nameof(SelectedEntryBytes));
        OnPropertyChanged(nameof(SelectedEntryFiles));
        OnPropertyChanged(nameof(ChosenSizeText));
    }

    /// <summary>The row whose findings the UI shows individually rather than as one count; see <see cref="LeftoverCandidateViewModel"/>.</summary>
    public bool IsLeftoverInstalls => Target.Kind == CleanupKind.LeftoverInstalls;

    /// <summary>Never pre-populated: every entry starts unticked and exactly the ticked ones are freed.</summary>
    public System.Collections.ObjectModel.ObservableCollection<LeftoverCandidateViewModel> LeftoverCandidates { get; } = [];

    public List<string> SelectedLeftoverPaths => LeftoverCandidates.Where(c => c.IsSelected).Select(c => c.Path).ToList();

    public bool ShowsNoLeftoversFound => IsLeftoverInstalls && !IsScanning && !IsWaiting && LeftoverCandidates.Count == 0;

    public string LeftoverWarningText => LocalizationService.Instance["CleanupLeftoverWarning"];

    /// <summary>A row whose findings are shown as two selectable groups; see <see cref="DriverDeviceCandidateViewModel"/> and <see cref="DriverPackageCandidateViewModel"/>.</summary>
    public bool IsDriverCleanup => Target.Kind == CleanupKind.DriverCleanup;

    /// <summary>Group A: devices no longer connected. Never pre-populated with a selection, same rule as
    /// <see cref="LeftoverCandidates"/>.</summary>
    public System.Collections.ObjectModel.ObservableCollection<DriverDeviceCandidateViewModel> DriverDeviceCandidates { get; } = [];

    /// <summary>Group B: old driver packages. Never pre-populated with a selection.</summary>
    public System.Collections.ObjectModel.ObservableCollection<DriverPackageCandidateViewModel> DriverPackageCandidates { get; } = [];

    public List<string> SelectedDriverDeviceInstanceIds =>
        DriverDeviceCandidates.Where(c => c.IsSelected).Select(c => c.InstanceId).ToList();

    public List<string> SelectedDriverPackageNames =>
        DriverPackageCandidates.Where(c => c.IsSelected).Select(c => c.PackageName).ToList();

    public bool ShowsNoDriverFindings => IsDriverCleanup && !IsScanning && !IsWaiting
        && DriverDeviceCandidates.Count == 0 && DriverPackageCandidates.Count == 0;

    public bool HasDriverDeviceCandidates => DriverDeviceCandidates.Count > 0;

    public bool HasDriverPackageCandidates => DriverPackageCandidates.Count > 0;

    public string DriverGroupDisconnectedText => LocalizationService.Instance["CleanupDriverGroupDisconnected"];

    public string DriverGroupOldPackagesText => LocalizationService.Instance["CleanupDriverGroupOldPackages"];

    public void SetDriverCandidates(
        IEnumerable<DriverDeviceCandidateDto>? devices, IEnumerable<DriverPackageCandidateDto>? packages)
    {
        DriverDeviceCandidates.Clear();
        DriverPackageCandidates.Clear();

        if (devices is not null)
            foreach (var device in devices)
            {
                var row = new DriverDeviceCandidateViewModel(device);
                row.PropertyChanged += OnCandidateSelectionChanged;
                DriverDeviceCandidates.Add(row);
            }

        if (packages is not null)
            foreach (var package in packages)
            {
                var row = new DriverPackageCandidateViewModel(package);
                row.PropertyChanged += OnCandidateSelectionChanged;
                DriverPackageCandidates.Add(row);
            }

        OnPropertyChanged(nameof(ShowsNoDriverFindings));
        OnPropertyChanged(nameof(HasDriverDeviceCandidates));
        OnPropertyChanged(nameof(HasDriverPackageCandidates));
        RaiseSelectedEntryFigures();
    }

    /// <summary>A row whose findings are shown as individually selectable rows; see <see cref="PythonVersionCandidateViewModel"/>.</summary>
    public bool IsOldPythonVersions => Target.Kind == CleanupKind.OldPythonVersions;

    /// <summary>Never pre-populated with a selection, same rule as <see cref="LeftoverCandidates"/>.</summary>
    public System.Collections.ObjectModel.ObservableCollection<PythonVersionCandidateViewModel> OldPythonVersionCandidates { get; } = [];

    public List<string> SelectedOldPythonVersionPaths =>
        OldPythonVersionCandidates.Where(c => c.IsSelected).Select(c => c.PythonExe).ToList();

    public bool ShowsNoOldPythonVersionsFound =>
        IsOldPythonVersions && !IsScanning && !IsWaiting && OldPythonVersionCandidates.Count == 0;

    public void SetOldPythonVersionCandidates(IEnumerable<PythonVersionCandidateDto>? candidates)
    {
        OldPythonVersionCandidates.Clear();

        if (candidates is not null)
            foreach (var candidate in candidates)
            {
                var row = new PythonVersionCandidateViewModel(candidate);
                row.PropertyChanged += OnCandidateSelectionChanged;
                OldPythonVersionCandidates.Add(row);
            }

        OnPropertyChanged(nameof(ShowsNoOldPythonVersionsFound));
        RaiseSelectedEntryFigures();
    }

    /// <summary>What the last scan found for a registry target, carried to Clean so it works only this list instead of scanning again. Per-entry exclusions (<see cref="ExcludedEntryPaths"/>) apply before the clean runs.</summary>
    public IReadOnlyList<RegistryFinding> RegistryFindings { get; private set; } = [];

    public void SetRegistryFindings(IReadOnlyList<RegistryFinding>? findings) => RegistryFindings = findings ?? [];

    /// <summary>Replaces the candidate list from a fresh scan; every new entry starts unselected.</summary>
    public void SetLeftoverCandidates(IEnumerable<LeftoverCandidateDto>? candidates)
    {
        LeftoverCandidates.Clear();

        if (candidates is not null)
            foreach (var candidate in candidates)
            {
                var row = new LeftoverCandidateViewModel(candidate);
                row.PropertyChanged += OnCandidateSelectionChanged;
                LeftoverCandidates.Add(row);
            }

        RaiseSelectedEntryFigures();
        OnPropertyChanged(nameof(ShowsSize));
        OnPropertyChanged(nameof(ShowsNothingFound));
        OnPropertyChanged(nameof(HasSizeCell));
        OnPropertyChanged(nameof(ShowsNoLeftoversFound));
    }
}
