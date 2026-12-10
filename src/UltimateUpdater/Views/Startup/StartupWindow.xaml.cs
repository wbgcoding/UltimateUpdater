using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UltimateUpdater.ViewModels.Startup;

namespace UltimateUpdater.Views.Startup;

/// <summary>
/// The Startup window: apps, services and scheduled tasks that run at sign-in or boot. Unowned and independent like the
/// uninstaller (see MainViewModel.ShowStartupManager); deliberately no DismissOnDeactivate, so working in the main window
/// leaves it open. The row menus are built from the view model's command lists, so the window holds no rules of its own.
/// </summary>
public partial class StartupWindow
{
    private readonly StartupViewModel _viewModel;

    internal StartupWindow(StartupViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        _viewModel = viewModel;

        Loaded += async (_, _) =>
        {
            try
            {
                await viewModel.OpenAsync();
            }
            catch (Exception ex)
            {
                // OpenAsync already catches what it can; an exception in an async void continuation would take the whole app down.
                viewModel.Logging.Error("Startup window: the first list load faulted unexpectedly.", ex);
            }
        };
        Closed += (_, _) => viewModel.Dispose();
        viewModel.ShortcutDialog = ShowShortcutDialogAsync;

        DialogKeyboard.CloseOnEscape(this, viewModel.TryClearSearchOnEscape);
        TitleBarHelp.BindF1(this, HelpTopic.Autostart);
        PreviewKeyDown += OnWindowKeyDown;
    }

    /// <summary>Ctrl+F puts the cursor in the search box, from anywhere in the window.</summary>
    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    /// <summary>Shows the add, edit or rename dialog (owned, non-modal) and answers true when the user saved it.</summary>
    private Task<bool> ShowShortcutDialogAsync(StartupShortcutDialogViewModel dialogModel)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new StartupShortcutDialog(dialogModel) { Owner = this };
        dialog.Closed += (_, _) => done.TrySetResult(dialog.Saved);
        dialog.Show();
        return done.Task;
    }

    /// <summary>The row menu is about to open: it is filled from the row's current command list, and a row with nothing to offer opens none.</summary>
    private void OnRowMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StartupRowViewModel row, ContextMenu: { } menu })
            return;

        FillRowMenu(menu, row);
        if (menu.Items.Count == 0)
            e.Handled = true;
    }

    /// <summary>Replaces the menu's items with the row's current command list (also what the review harness opens a menu with).</summary>
    internal void FillRowMenu(System.Windows.Controls.ContextMenu menu, StartupRowViewModel row)
    {
        menu.Items.Clear();
        foreach (var item in row.Menu)
            menu.Items.Add(BuildItem(item));
    }

    private System.Windows.Controls.MenuItem BuildItem(StartupMenuItem entry)
    {
        var item = new System.Windows.Controls.MenuItem
        {
            Header = entry.Header,
            IsEnabled = entry.IsEnabled,
            Style = (Style)FindResource(entry.HasChildren ? "RowSubmenuItem" : "RowMenuItem"),
        };

        if (entry.HasChildren)
        {
            foreach (var child in entry.Children)
                item.Items.Add(BuildItem(child));
        }
        else
        {
            if (entry.IsChecked)
            {
                item.IsCheckable = true;
                item.IsChecked = true;
            }

            item.Click += async (_, _) => await _viewModel.InvokeMenuItemAsync(entry);
        }

        return item;
    }
}
