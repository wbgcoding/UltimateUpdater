using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Settings;

// "Report a problem" in the About section: the same action as the help window's button.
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
}
