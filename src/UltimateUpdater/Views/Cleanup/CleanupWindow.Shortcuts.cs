using System.Windows.Input;

namespace UltimateUpdater.Views.Cleanup;

// Keyboard shortcuts that run window code: Ctrl+H (earlier cleanups) and Ctrl+Enter (clean). F5 binds straight to the view model's rescan command in XAML.
public partial class CleanupWindow
{
    /// <summary>Ctrl+H: opens the earlier-cleanups window, the same path as its toolbar button.</summary>
    public static readonly RoutedUICommand ShowHistoryShortcut = new("History", nameof(ShowHistoryShortcut), typeof(CleanupWindow));

    /// <summary>Ctrl+Enter: starts a cleanup the way the Clean button does, so the red confirmation always comes first. Never runs without it.</summary>
    public static readonly RoutedUICommand CleanShortcut = new("Clean", nameof(CleanShortcut), typeof(CleanupWindow));

    private void RegisterShortcuts()
    {
        CommandBindings.Add(new CommandBinding(ShowHistoryShortcut, (_, e) =>
        {
            ShowHistoryWindow(expandNewest: false);
            e.Handled = true;
        }));

        // Same conditions as the button: visible while choosing, enabled when something can be cleaned.
        CommandBindings.Add(new CommandBinding(
            CleanShortcut,
            (_, e) =>
            {
                OnClean(this, new System.Windows.RoutedEventArgs());
                e.Handled = true;
            },
            (_, e) =>
            {
                e.CanExecute = _viewModel.IsChoosing && _viewModel.CanClean;
                e.Handled = true;
            }));
    }
}
