using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Popups;

/// <summary>Backs the small "Updated to x.y.z" window shown once after the app was updated; its button opens this version's changes in the app's own changelog window.</summary>
public partial class WhatsNewViewModel : ObservableObject
{
    private readonly LoggingService _logging;

    public LocalizationService Loc => LocalizationService.Instance;

    public Version From { get; }

    public Version To { get; }

    public string Title => string.Format(Loc["WhatsNewTitle"], To.ToString(3));

    public string Body => string.Format(Loc["WhatsNewBody"], From.ToString(3), To.ToString(3));

    /// <summary>Raised by the button with the view model of the changelog window to open; the host opens it.</summary>
    public event Action<ChangelogViewModel>? ChangesRequested;

    public WhatsNewViewModel(Version from, Version to, LoggingService logging)
    {
        From = from;
        To = to;
        _logging = logging;
    }

    /// <summary>The entry of this version from the embedded changelog; a version without one shows the usual "no release notes" text.</summary>
    internal ChangelogViewModel CreateChangelog() =>
        new(Loc["AppTitle"], To.ToString(3),
            ChangelogCatalog.Exact(To, _logging)?.Body ?? Loc["ChangelogNone"],
            $"{SettingsViewModel.RepositoryUrl}/releases/tag/v{To.ToString(3)}", _logging);

    [RelayCommand]
    private void ShowChanges() => ChangesRequested?.Invoke(CreateChangelog());
}
