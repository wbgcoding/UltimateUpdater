using CommunityToolkit.Mvvm.ComponentModel;

namespace UltimateUpdater.ViewModels.Cleanup;

// The line that says what the Windows admin prompt is for, shown only while the prompt this window raised is up.
public partial class CleanupViewModel
{
    /// <summary>"Windows asks for admin rights for: 4 clean up tasks"; empty whenever no prompt is up.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasElevationPromptText))]
    private string elevationPromptText = string.Empty;

    public bool HasElevationPromptText => ElevationPromptText.Length > 0;

    private void OnElevationPromptShown(ElevationSummary summary)
    {
        // Only a prompt this window raised itself: the helper is shared, and the main window shows its own line.
        if (!_windowAttached || !IsBusy)
            return;

        var text = summary.LineText(UltimateUpdater.Resources.Strings.Get);
        _dispatcher.BeginInvoke(() => ElevationPromptText = text);
    }

    private void OnElevationPromptEnded() => _dispatcher.BeginInvoke(() => ElevationPromptText = string.Empty);
}
