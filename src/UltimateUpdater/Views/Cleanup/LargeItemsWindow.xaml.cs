using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Views.Cleanup;

/// <summary>
/// Storage usage: the largest files and folders of the ticked drives, opened from the cleanup window and owned by it.
/// A work window: Escape closes it, a click elsewhere does not.
/// </summary>
public partial class LargeItemsWindow : FluentWindow
{
    private readonly LargeItemsViewModel _viewModel;
    private readonly SettingsService? _settings;
    private WindowState _lastShownState = WindowState.Normal;

    public LargeItemsWindow(LargeItemsViewModel viewModel, SettingsService? settings = null)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        _viewModel = viewModel;
        _settings = settings;

        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitToWorkArea(this);

        // Remembered size and place, else the default clamped to the screen the cleanup window is on.
        var declaredSize = new System.Windows.Size(Width, Height);
        SourceInitialized += (_, _) =>
            WindowPlacementRestore.Apply(this, settings?.Current.Ui.LargeItemsWindowPlacement, declaredSize);
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
                _lastShownState = WindowState;
        };
        Loaded += async (_, _) => await viewModel.LoadLastAsync();
        Closing += (_, _) =>
        {
            viewModel.CancelScan();
            SavePlacement();
        };
    }

    /// <summary>Remembers size, place and the maximised flag when the window closes; a window that was never shown has nothing to keep.</summary>
    private void SavePlacement()
    {
        if (_settings is null || !IsLoaded
            || WindowPlacementRestore.Capture(this, _lastShownState == WindowState.Maximized) is not { } placement)
            return;

        _settings.Current.Ui.LargeItemsWindowPlacement = placement;
        _settings.SaveDeferred();
    }

    /// <summary>The list the open tab shows.</summary>
    private System.Windows.Controls.ListBox ActiveList =>
        LargeItemsFoldersTab.IsChecked == true ? LargeItemsFoldersList : LargeItemsFilesList;

    private void OnTabChecked(object sender, RoutedEventArgs e)
    {
        // Checked fires while the window is still being built, before the lists and the view model exist.
        if (LargeItemsFilesList is null || LargeItemsFoldersList is null || _viewModel is null)
            return;

        var folders = LargeItemsFoldersTab.IsChecked == true;
        _viewModel.ShowFolders = folders;
        LargeItemsFilesList.Visibility = folders ? Visibility.Collapsed : Visibility.Visible;
        LargeItemsFoldersList.Visibility = folders ? Visibility.Visible : Visibility.Collapsed;
        LargeItemsOpenFolderButton.IsEnabled = ActiveList.SelectedItem is LargeItemRowViewModel;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        LargeItemsOpenFolderButton.IsEnabled = ActiveList.SelectedItem is LargeItemRowViewModel;

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (ActiveList.SelectedItem is LargeItemRowViewModel row)
            _viewModel.OpenFolderCommand.Execute(row);
    }
}
