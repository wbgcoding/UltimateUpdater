using System.Globalization;
using System.Runtime.InteropServices;
using UltimateUpdater.Services.SelfUpdate;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Services.App;

/// <summary>Everything the short problem report names, already read from the app: no file content, no user data.</summary>
public sealed record ProblemReportInput(
    string Version,
    bool Portable,
    string WindowsVersion,
    string Architecture,
    string UiLanguage,
    string Theme,
    int EnabledSources,
    IReadOnlyList<HistoryEntry> RecentFailures,
    IReadOnlyList<string> RecentLogLines);

/// <summary>How the clipboard copy of a problem report ended; the browser page opens either way.</summary>
public enum ProblemReportOutcome
{
    Copied,
    CopyFailed,
}

/// <summary>
/// The "report a problem" action: a short, offline report for the clipboard (versions, install kind, a few recent
/// failures and warning lines, every line redacted the way the log and <see cref="ErrorReportBuilder"/> redact) and the
/// new-issue page on the project site. The page address carries nothing but the app version; the report travels only
/// by the user's own paste. Nothing is sent by the app.
/// </summary>
public static class ProblemReport
{
    internal const int MaxFailures = 3;
    internal const int MaxLogLines = 20;
    private const int MaxFailureTextLength = 300;

    private static SettingsService? _settings;
    private static HistoryService? _history;
    private static LoggingService? _logging;

    /// <summary>Wired once at startup so the report can read the settings, the history and the log of this run.</summary>
    internal static void Configure(SettingsService settings, HistoryService history, LoggingService logging)
    {
        _settings = settings;
        _history = history;
        _logging = logging;
    }

    /// <summary>The finished clipboard text. The whole text goes through <see cref="DiagnosticsBundle.Scrub"/> (the log redaction, the user name as a path segment, the machine name) as the last step, the same pass the diagnostics bundle uses, so nothing of this user or PC reaches a public issue whatever a line carried.</summary>
    public static string BuildClipboardText(ProblemReportInput input)
    {
        var lines = new List<string>
        {
            $"App version: {input.Version}",
            $"Install kind: {(input.Portable ? "portable" : "installed")}",
            $"Windows: {input.WindowsVersion}",
            $"Architecture: {input.Architecture}",
            $"Language: {input.UiLanguage}",
            $"Theme: {input.Theme}",
            $"Enabled sources: {input.EnabledSources}",
            string.Empty,
            "Recent failures:",
        };

        var failures = input.RecentFailures.Take(MaxFailures).ToList();
        lines.AddRange(failures.Count == 0 ? ["  none"] : failures.Select(FailureLine));

        lines.Add(string.Empty);
        lines.Add("Recent warnings and errors in the log:");
        var logLines = input.RecentLogLines.TakeLast(MaxLogLines).ToList();
        lines.AddRange(logLines.Count == 0 ? ["  none"] : logLines.Select(line => "  " + line.Trim()));

        return DiagnosticsBundle.Scrub(string.Join(Environment.NewLine, lines));
    }

    /// <summary>The new-issue page of the project with a title naming the version. No other data rides in the address.</summary>
    public static Uri IssueUrl(string version) =>
        new($"{SettingsViewModel.RepositoryUrl}/issues/new?title={Uri.EscapeDataString("Problem in " + version)}");

    /// <summary>Reads the current state of the app into a report input.</summary>
    internal static ProblemReportInput Collect()
    {
        var sources = _settings?.Current.Sources;
        var enabled = SourceRegistry.KnownIds.Count(id => sources?.GetValueOrDefault(id, true) ?? true);

        var failures = _history is null
            ? []
            : _history.Read(100)
                .Where(entry => !entry.Success && !entry.IsCancelled && !entry.IsNotApplicable && !entry.IsManualHandoff)
                .Take(MaxFailures)
                .ToList();

        return new ProblemReportInput(
            SelfUpdateService.CurrentVersion,
            AppPaths.IsPortable,
            ErrorReportBuilder.WindowsVersionText(),
            RuntimeInformation.OSArchitecture.ToString(),
            LocalizationService.Instance.CurrentLanguage,
            _settings?.Current.Ui.Theme ?? "system",
            enabled,
            failures,
            _logging?.ReadRecentProblems(MaxLogLines) ?? []);
    }

    /// <summary>
    /// Copies the report, then opens the new-issue page. A failed copy (the clipboard held open by another process)
    /// is reported back instead of thrown; the page opens anyway so the user can describe the problem by hand.
    /// </summary>
    internal static ProblemReportOutcome Report(Action<string> clipboardWriter, Action<string> openUrl)
    {
        var input = Collect();
        var outcome = ProblemReportOutcome.Copied;
        try
        {
            clipboardWriter(BuildClipboardText(input));
        }
        catch (ExternalException)
        {
            outcome = ProblemReportOutcome.CopyFailed;
        }

        openUrl(IssueUrl(input.Version).AbsoluteUri);
        return outcome;
    }

    private static string FailureLine(HistoryEntry entry)
    {
        var change = string.IsNullOrEmpty(entry.ToVersion) ? entry.FromVersion : $"{entry.FromVersion} to {entry.ToVersion}";
        var error = (entry.Error ?? string.Empty)
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "no message";
        if (error.Length > MaxFailureTextLength)
            error = error[..MaxFailureTextLength];

        return string.Create(CultureInfo.InvariantCulture,
            $"  {entry.Timestamp:yyyy-MM-dd HH:mm} {entry.Action} {entry.Name} ({entry.SourceId}) {change}: {error}");
    }
}
