using System.Windows;
using UltimateUpdater.ViewModels.Startup;

namespace UltimateUpdater.Views.Startup;

/// <summary>
/// Adds a startup shortcut, edits the program and arguments of one, or renames an entry. Owned and non-modal like the
/// app's other dialogs: a click in the Startup window closes it, unless something was typed (that input is not thrown
/// away by a stray click). Save stays off until the request could pass; the editor checks it again.
/// </summary>
public partial class StartupShortcutDialog
{
    private readonly StartupShortcutDialogViewModel _viewModel;

    internal StartupShortcutDialog(StartupShortcutDialogViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        _viewModel = viewModel;
        viewModel.BrowseRequested = Browse;

        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitHeightToContent(this);
        DismissOnDeactivate.Attach(this, () => !viewModel.IsDirty);

        Loaded += (_, _) =>
        {
            var first = viewModel.IsNameReadOnly ? TargetBox : NameBox;
            first.Focus();
            first.SelectAll();
        };
    }

    /// <summary>True when the user pressed Save; read after the window closed.</summary>
    internal bool Saved { get; private set; }

    private string? Browse()
    {
        var picker = new Microsoft.Win32.OpenFileDialog { CheckFileExists = true, Multiselect = false };
        return picker.ShowDialog(this) == true ? picker.FileName : null;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanSave)
            return;

        Saved = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
