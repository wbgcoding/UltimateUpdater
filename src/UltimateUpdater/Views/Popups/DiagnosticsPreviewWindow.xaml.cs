using System.IO;
using System.Windows;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Views.Popups;

/// <summary>
/// Shows everything the diagnostics package will contain, one tab per file, and saves it as a zip where the user picks.
/// Owned by the window that asked (help or settings), non-modal, closed by Escape, Cancel or a click in the owner.
/// </summary>
public partial class DiagnosticsPreviewWindow : FluentWindow
{
    private readonly DiagnosticsPreviewViewModel _viewModel;

    public DiagnosticsPreviewWindow(DiagnosticsPreviewViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        DialogKeyboard.CloseOnEscape(this);
        DismissOnDeactivate.Attach(this, canDismiss: () => !_viewModel.IsSaving);
        Closed += (_, _) => viewModel.Dispose();
    }

    /// <summary>
    /// Reads the live state off the UI thread, then opens the preview owned by <paramref name="owner"/>. The owner is set
    /// before <c>Show</c>, then the click-away close is attached (the shared owned-dialog pattern).
    /// </summary>
    public static async Task ShowForAsync(Window owner, LoggingService logging)
    {
        IReadOnlyList<DiagnosticsPart> parts;
        try
        {
            parts = await Task.Run(DiagnosticsBundle.CollectLive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            logging.Warn($"The diagnostics could not be collected: {ex.Message}");
            return;
        }

        // The owner may have been closed while the log was read.
        if (!owner.IsVisible)
            return;

        var window = new DiagnosticsPreviewWindow(new DiagnosticsPreviewViewModel(parts, logging)) { Owner = owner };
        window.Show();
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e) => Close();
}
