using System.Windows;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Views.Popups;

/// <summary>
/// The small "Updated to x.y.z" window shown once after a self-update. Owned by the main window like the other
/// dialogs, but not dismissed by a click in it: it opens at start while the user may be looking elsewhere, and a stray
/// click in the main window should not make it vanish unread.
/// </summary>
public partial class WhatsNewWindow : FluentWindow
{
    public WhatsNewWindow(WhatsNewViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitHeightToContent(this);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
