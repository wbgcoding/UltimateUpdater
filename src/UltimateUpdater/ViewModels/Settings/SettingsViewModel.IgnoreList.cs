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

// The ignore list dialog and its change notifications.
public partial class SettingsViewModel : ObservableObject
{
    /// <summary>Opens the ignore-list dialog, seeded with the row-name snapshot taken when this window was constructed. Non-modal, one window per kind.</summary>
    [RelayCommand]
    private void ShowIgnoreList()
    {
        var existing = Application.Current?.Windows.OfType<IgnoreListWindow>().FirstOrDefault(open => open.IsLoaded);
        if (existing is not null)
        {
            existing.Activate();
            return;
        }

        var ignoreList = CreateIgnoreListViewModel();
        var window = new IgnoreListWindow(ignoreList);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openIgnoreList, ignoreList))
                _openIgnoreList = null;
        };

        // Owned by the settings window so it closes with it; the main window is the fallback owner.
        window.Owner = Application.Current?.Windows.OfType<SettingsWindow>().FirstOrDefault(open => open.IsLoaded)
                       ?? Application.Current?.MainWindow;
        window.Show();
    }

    /// <summary>Raised when the ignore list dialog removed entries; the owner re-reads the table's ignore marks.</summary>
    public event Action? IgnoreListChanged;

    /// <summary>Raised after a factory reset deleted the app's files, so whoever holds them in memory (enrichment cache, rollback index, table view state) drops them too.</summary>
    public event Action? DataReset;

    internal IgnoreListViewModel CreateIgnoreListViewModel()
    {
        var viewModel = new IgnoreListViewModel(_settings, _ignoredPackageNames);
        viewModel.Changed += () => IgnoreListChanged?.Invoke();
        _openIgnoreList = viewModel;
        return viewModel;
    }

    /// <summary>The ignore list dialog while open, so a reset or an ignore made in the table can make it re-read its list.</summary>
    private IgnoreListViewModel? _openIgnoreList;

    /// <summary>The table changed the ignore list (the main view model forwards its marks event here).</summary>
    internal void RefreshOpenIgnoreList() => _openIgnoreList?.Refresh();
}
