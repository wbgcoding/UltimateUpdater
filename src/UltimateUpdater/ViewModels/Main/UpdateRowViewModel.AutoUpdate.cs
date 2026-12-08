using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Main;

// The row menu's two choices for the automatic update run: "update this one automatically" (only meaningful while the
// run is limited to a list) and "never update this one automatically". Both read the settings live when the menu opens.
public partial class UpdateRowViewModel
{
    public string RowAutoUpdateListedHeader => LocalizationService.Instance["RowAutoUpdateListed"];

    public string RowAutoUpdateNeverHeader => LocalizationService.Instance["RowAutoUpdateNever"];

    /// <summary>The package is on the list the automatic run is limited to.</summary>
    public bool IsAutoUpdateListed => _actions?.IsAutoUpdateListed(this) ?? false;

    /// <summary>The package is excluded from the automatic run.</summary>
    public bool IsAutoUpdateNever => _actions?.IsAutoUpdateNever(this) ?? false;

    /// <summary>The list entry is offered only while the automatic run is limited to a list, and only for a row that can be installed.</summary>
    public bool ShowAutoUpdateListedEntry => CanInstall && (_actions?.AutoUpdateLimitedToList ?? false);

    public bool ShowAutoUpdateNeverEntry => CanInstall;

    [RelayCommand]
    private void ToggleAutoUpdateListed() => _actions?.ToggleAutoUpdateListed(this);

    [RelayCommand]
    private void ToggleAutoUpdateNever() => _actions?.ToggleAutoUpdateNever(this);

    /// <summary>Re-reads the two marks and the visibility of the list entry after the settings changed.</summary>
    internal void RefreshAutoUpdateState()
    {
        OnPropertyChanged(nameof(IsAutoUpdateListed));
        OnPropertyChanged(nameof(IsAutoUpdateNever));
        OnPropertyChanged(nameof(ShowAutoUpdateListedEntry));
        OnPropertyChanged(nameof(ShowAutoUpdateNeverEntry));
    }

    private void RefreshAutoUpdateText()
    {
        OnPropertyChanged(nameof(RowAutoUpdateListedHeader));
        OnPropertyChanged(nameof(RowAutoUpdateNeverHeader));
    }
}
