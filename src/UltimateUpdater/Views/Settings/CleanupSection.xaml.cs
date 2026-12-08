using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Views.Settings;

public partial class CleanupSection
{
    public CleanupSection()
    {
        InitializeComponent();
    }

    /// <summary>Commits the typed backup folder into the view model. The box commits on LostFocus, which
    /// Escape or a click on another window never raises; without this the typed folder would be dropped
    /// without a word.</summary>
    public void CommitPendingEdits() =>
        CleanupBackupFolderBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();

    /// <summary>Puts the box back to what the view model kept when it refused the typed folder (the binding
    /// does not re-read a value the source changed while it was being set).</summary>
    private void OnBackupFolderBoxLostFocus(object sender, RoutedEventArgs e) =>
        ((FrameworkElement)sender).GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateTarget();

    /// <summary>Opens the "set separately" expander of the Data section and scrolls it into view: the
    /// registry backup count lives there now. Reuses the window's section scroll, which opens an expander.</summary>
    private void OnRegistryBackupMovedClicked(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is SettingsWindow window)
            window.ScrollToSection(new ListBoxItem { Tag = "RetentionDetailsExpander" });
    }
}
