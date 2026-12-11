using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>The button of a row the app cannot remove itself: it opens Windows' own list of installed apps.</summary>
public sealed partial class UninstallRowViewModel
{
    /// <summary>The one Windows Settings page the button opens; <see cref="UriLauncher"/> allows exactly this text.</summary>
    internal const string WindowsAppsUri = "ms-settings:appsfeatures";

    /// <summary>
    /// True for a locked program or Store app, and for a row whose removal was refused as not removable or untrusted:
    /// the list in Windows Settings may still remove it. Never for a driver or an update, which that list does not hold.
    /// </summary>
    public bool ShowsOpenWindowsApps =>
        (IsLocked && Entry.Kind is UninstallEntryKind.Program or UninstallEntryKind.StoreApp)
        || (State == UninstallRowState.Failed && WasRefused);

    /// <summary>True when the planner refused the removal (not removable or untrusted): a fact about the run, not a text, so a language switch never hides the Windows Settings button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsOpenWindowsApps))]
    private bool wasRefused;

    public string OpenWindowsAppsText => LocalizationService.Instance["UninstallerOpenWindowsApps"];

    public string OpenWindowsAppsTip => LocalizationService.Instance["UninstallerOpenWindowsAppsTip"];

    private void RefreshWindowsAppsText()
    {
        OnPropertyChanged(nameof(OpenWindowsAppsText));
        OnPropertyChanged(nameof(OpenWindowsAppsTip));
    }

    [RelayCommand]
    private void OpenWindowsApps() => Actions?.Launch(WindowsAppsUri);
}
