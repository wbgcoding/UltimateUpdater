using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UltimateUpdater.ViewModels.Uninstall;

public sealed partial class UninstallerViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstalledColumnWidth))]
    private bool showsInstalledColumn = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastUsedColumnWidth))]
    private bool showsLastUsedColumn = true;

    public GridLength InstalledColumnWidth => new(ShowsInstalledColumn ? 108 : 0);

    public GridLength LastUsedColumnWidth => new(ShowsLastUsedColumn ? 108 : 0);

    internal void SetTableWidth(double width)
    {
        ShowsInstalledColumn = width >= 1000;
        ShowsLastUsedColumn = width >= 940;
    }
}
