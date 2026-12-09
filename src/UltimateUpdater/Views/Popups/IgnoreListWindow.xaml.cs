using System.Windows;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Views.Popups;

/// <summary>
/// Manages the ignore list: every ignored package/version, with a remove button per row and a
/// remove-all behind a confirmation. Opened from the settings sources card; non-modal, same idiom as
/// every other owned dialog in this app.
/// </summary>
public partial class IgnoreListWindow : FluentWindow
{
    public IgnoreListWindow(IgnoreListViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitHeightToContent(this);

        DismissOnDeactivate.Attach(this);
    }

    /// <summary>
    /// Opens the ignore list, or raises the one already open: the settings window and the main window share
    /// this, so there is never a second list. <paramref name="create"/> builds the view model only when a new
    /// window is needed; <paramref name="onClosed"/> gets it back when that window closes.
    /// </summary>
    public static IgnoreListWindow ShowSingle(
        Func<IgnoreListViewModel> create, Window? owner, Action<IgnoreListViewModel>? onClosed = null)
    {
        var existing = Application.Current?.Windows.OfType<IgnoreListWindow>().FirstOrDefault(open => open.IsLoaded);
        if (existing is not null)
        {
            existing.Activate();
            return existing;
        }

        var viewModel = create();
        var window = new IgnoreListWindow(viewModel);
        window.Closed += (_, _) => onClosed?.Invoke(viewModel);
        window.Owner = owner;
        window.Show();
        return window;
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
