using System.Windows;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Views.Cleanup;

/// <summary>
/// The editor of one custom cleanup task, opened from the cleanup window and owned by it. Escape closes it without
/// saving, Enter saves, a click in another window leaves it open: the user is in the middle of writing a rule.
/// </summary>
public partial class CustomCleanupTaskWindow : FluentWindow
{
    private readonly CustomCleanupTaskEditorViewModel _viewModel;

    public CustomCleanupTaskWindow(CustomCleanupTaskEditorViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        _viewModel = viewModel;
        DataContext = viewModel;
        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitHeightToContent(this);

        viewModel.Saved += (_, _) => Close();
        Closed += (_, _) => viewModel.Dispose();
    }

    private void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        if (PickFolder(_viewModel.Folder) is { } picked)
            _viewModel.Folder = picked;
    }

    private void OnBrowseDestination(object sender, RoutedEventArgs e)
    {
        if (PickFolder(_viewModel.Destination) is { } picked)
            _viewModel.Destination = picked;
    }

    /// <summary>The system folder picker, starting in the folder already typed when it exists; null when cancelled.</summary>
    private string? PickFolder(string current)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Multiselect = false };
        if (!string.IsNullOrWhiteSpace(current) && System.IO.Directory.Exists(current))
            dialog.InitialDirectory = current;

        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
