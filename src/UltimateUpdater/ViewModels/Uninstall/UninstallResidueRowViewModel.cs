using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Startup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// One service, scheduled task or autostart entry that still starts a file of a removed program. Display only: the one
/// command asks the owner to open the Startup window on the entry, where it can be turned off. Nothing here changes it.
/// </summary>
public sealed partial class UninstallResidueRowViewModel(UninstallResidue residue, Action<StartupKind, string>? openStartup) : ObservableObject
{
    public UninstallResidue Residue { get; } = residue;

    public string Name => Residue.Name;

    public string Path => Residue.ExecutablePath;

    public LocalizationService Loc => LocalizationService.Instance;

    public string KindText => LocalizationService.Instance[Residue.Kind switch
    {
        UninstallResidueKind.Service => "UninstallerResidueService",
        UninstallResidueKind.Task => "UninstallerResidueTask",
        _ => "UninstallerResidueAutostart",
    }];

    public string StateText => LocalizationService.Instance[Residue.Enabled ? "UninstallerResidueEnabled" : "UninstallerResidueDisabled"];

    /// <summary>The button shows only when the window that owns the uninstaller can open the Startup window.</summary>
    public bool CanOpenStartup => openStartup is not null;

    /// <summary>The tab of the Startup window that lists this kind of entry.</summary>
    internal StartupKind StartupKind => Residue.Kind switch
    {
        UninstallResidueKind.Service => StartupKind.Service,
        UninstallResidueKind.Task => StartupKind.Task,
        _ => StartupKind.App,
    };

    public void RefreshText()
    {
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(StateText));
    }

    [RelayCommand]
    private void OpenStartup() => openStartup?.Invoke(StartupKind, Residue.Name);
}
