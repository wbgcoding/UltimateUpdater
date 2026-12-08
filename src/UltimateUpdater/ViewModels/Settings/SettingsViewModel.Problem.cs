using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Settings;

// "Report a problem" and "Save diagnostics" in the About section: the same actions as the help window's buttons.
public partial class SettingsViewModel : ObservableObject
{
    /// <summary>Where the report text goes; replaced in tests, the real clipboard otherwise.</summary>
    internal Action<string> ClipboardWriter { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>Opens the new-issue page; replaced in tests, the default browser otherwise.</summary>
    internal Action<string>? UrlOpener { get; set; }

    /// <summary>True once the short report is on the clipboard: the line under the button asks to paste it into the issue.</summary>
    [ObservableProperty]
    private bool reportCopied;

    /// <summary>True when the clipboard was held open by another process and the report could not be copied.</summary>
    [ObservableProperty]
    private bool reportCopyFailed;

    /// <summary>Opens the app's own changelog window with every release of the running major.minor, newest first. Owned by the settings window, one window per kind.</summary>
    [RelayCommand]
    private void ShowAppChangelog()
    {
        var running = Services.SelfUpdate.SelfUpdateService.CurrentVersion;
        var releases = Version.TryParse(running, out var version)
            ? ChangelogCatalog.SameMinor(new Version(version.Major, version.Minor, Math.Max(version.Build, 0)), _logging)
            : [];
        var text = releases.Count == 0
            ? Loc["ChangelogNone"]
            : ChangelogCatalog.FormatReleases(
                releases, Loc["AboutChangelogHeader"], Loc["AboutChangelogHeaderNoDate"], CultureInfo.CurrentUICulture);
        var viewModel = new ChangelogViewModel(
            Loc["AppTitle"], MinorText(running), text, $"{RepositoryUrl}/blob/main/CHANGELOG.md", _logging);

        var existing = Application.Current?.Windows.OfType<ChangelogWindow>().FirstOrDefault(open => open.IsLoaded);
        existing?.Close();

        var window = new ChangelogWindow(viewModel)
        {
            Owner = Application.Current?.Windows.OfType<SettingsWindow>().FirstOrDefault(open => open.IsLoaded)
                    ?? Application.Current?.MainWindow,
        };
        window.Show();
    }

    private static string MinorText(string running) =>
        Version.TryParse(running, out var version) ? $"{version.Major}.{version.Minor}" : running;

    [RelayCommand]
    private void ReportProblem()
    {
        var outcome = ProblemReport.Report(ClipboardWriter, UrlOpener ?? (url => UriLauncher.LaunchDetached(url, _logging)));
        ReportCopied = outcome == ProblemReportOutcome.Copied;
        ReportCopyFailed = outcome == ProblemReportOutcome.CopyFailed;
    }

    /// <summary>Opens the diagnostics preview owned by the settings window; nothing is written until the user saves there.</summary>
    [RelayCommand]
    private void SaveDiagnostics()
    {
        var owner = Application.Current?.Windows.OfType<SettingsWindow>().FirstOrDefault(open => open.IsLoaded)
                    ?? Application.Current?.MainWindow;
        if (owner is not null)
            _ = Background.Run(DiagnosticsPreviewWindow.ShowForAsync(owner, _logging), _logging, "diagnostics preview");
    }
}
