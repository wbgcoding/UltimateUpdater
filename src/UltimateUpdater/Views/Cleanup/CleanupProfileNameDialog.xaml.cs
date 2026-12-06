using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Views.Cleanup;

/// <summary>
/// Asks for the name of a cleanup profile. One field, Save and Cancel; Enter saves, Escape closes. An empty
/// name or one that belongs to a built-in profile is refused inline, so the dialog stays open and says why.
/// </summary>
public partial class CleanupProfileNameDialog : FluentWindow
{
    public LocalizationService Loc => LocalizationService.Instance;

    /// <summary>The accepted, trimmed name; meaningful only after the dialog returned true.</summary>
    public string ProfileName { get; private set; } = string.Empty;

    public CleanupProfileNameDialog(string suggestedName)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = this;
        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitHeightToContent(this);

        NameBox.Text = suggestedName;
        NameBox.CaretIndex = NameBox.Text.Length;
        Loaded += (_, _) => NameBox.SelectAll();
    }

    /// <summary>Shows the dialog over the active window and returns the chosen name, or null when the user cancelled. Headless runs answer null.</summary>
    public static string? Ask(string suggestedName)
    {
        if (Dialogs.SuppressInteractiveDialogs)
            return null;

        var dialog = new CleanupProfileNameDialog(suggestedName);
        var owner = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? System.Windows.Application.Current?.MainWindow;
        if (owner is not null && owner.IsVisible)
            dialog.Owner = owner;

        return DialogKeyboard.ShowModal(dialog) == true ? dialog.ProfileName : null;
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e) => ErrorText.Text = string.Empty;

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            ErrorText.Text = Loc["CleanupProfileNameEmpty"];
            NameBox.Focus();
            return;
        }

        if (CleanupProfileStore.IsBuiltInName(name))
        {
            ErrorText.Text = Loc["CleanupProfileNameReserved"];
            NameBox.Focus();
            return;
        }

        ProfileName = name;
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
