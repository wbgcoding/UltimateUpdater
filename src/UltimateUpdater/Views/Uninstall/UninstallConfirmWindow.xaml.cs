using System.Windows;
using System.Windows.Input;

namespace UltimateUpdater.Views.Uninstall;

/// <summary>
/// The confirmation before an uninstall run: the programs about to go with their size and risk, the room they free, the
/// restore point line and, for a Risky selection, the sentence to tick. Owned by the uninstaller window and shown
/// modally (<see cref="Dialogs.ConfirmUninstall"/>); the result is the dialog result, true only on the Uninstall button.
/// </summary>
public partial class UninstallConfirmWindow
{
    public UninstallConfirmWindow(UninstallConfirmViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitHeightToContent(this);

        // Enter must never remove programs: the destructive button is not the default, and the safe one has the focus first.
        FocusManager.SetFocusedElement(this, CancelButton);
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
