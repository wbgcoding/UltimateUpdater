using CommunityToolkit.Mvvm.ComponentModel;

namespace UltimateUpdater.ViewModels.Main;

// The line in the install band that says what the Windows admin prompt is for, shown only while that prompt is up.
public partial class MainViewModel
{
    /// <summary>"Windows asks for admin rights for: 3 installs"; empty whenever no prompt is up.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasElevationPromptText))]
    private string elevationPromptText = string.Empty;

    public bool HasElevationPromptText => ElevationPromptText.Length > 0;

    /// <summary>Hooks the host's prompt events; the events come from whatever thread started the worker, so each hop goes to the dispatcher.</summary>
    private void WireElevationPrompt()
    {
        if (_elevated is null)
            return;

        _elevated.BeforePrompt += summary =>
        {
            // The text is built on the UI thread: the localisation read belongs there with the property it feeds.
            _dispatcher.BeginInvoke(() =>
            {
                if (IsInstalling)
                    ElevationPromptText = summary.LineText(UltimateUpdater.Resources.Strings.Get);
            });
        };
        _elevated.PromptEnded += () => _dispatcher.BeginInvoke(() => ElevationPromptText = string.Empty);
    }
}
