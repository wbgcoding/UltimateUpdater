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

    [RelayCommand]
    private void ReportProblem()
    {
        var outcome = ProblemReport.Report(ClipboardWriter, UrlOpener ?? (url => UriLauncher.LaunchDetached(url, _logging)));
        ReportCopied = outcome == ProblemReportOutcome.Copied;
        ReportCopyFailed = outcome == ProblemReportOutcome.CopyFailed;
    }

    /// <summary>Opens the diagnostics preview owned by <paramref name="owner"/>, the settings window; nothing is written until the user saves there.</summary>
    [RelayCommand]
    private void SaveDiagnostics(System.Windows.Window? owner)
    {
        if (owner is not null)
            _ = Background.Run(DiagnosticsPreviewWindow.ShowForAsync(owner, _logging), _logging, "diagnostics preview");
    }
}
