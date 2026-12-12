using System.Globalization;
using System.Runtime.InteropServices;
using UltimateUpdater.Services.Help;

namespace UltimateUpdater.Tests;

/// <summary>
/// The "report a problem" report: what it names, that no user path survives into it, that the page address carries only
/// the version, and that both buttons (help window, About) copy first and open the page either way.
/// </summary>
public class ProblemReportTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("uu-problem-report-").FullName;

    public void Dispose() => Directory.Delete(_tempDir, true);

    private static ProblemReportInput Input(
        IReadOnlyList<HistoryEntry>? failures = null, IReadOnlyList<string>? logLines = null) =>
        new("2.4.1", false, "10.0.26100.4652", "X64", "de", "dark", 14, failures ?? [], logLines ?? []);

    private static HistoryEntry Failure(string name, string error) => new()
    {
        Timestamp = new DateTimeOffset(2026, 7, 19, 9, 30, 0, TimeSpan.Zero),
        SourceId = "winget",
        ItemId = name,
        Name = name,
        FromVersion = "1.0",
        ToVersion = "1.1",
        Success = false,
        Error = error,
    };

    [Fact]
    public void Report_contains_version_and_windows_build()
    {
        var text = ProblemReport.BuildClipboardText(Input());

        Assert.Contains("App version: 2.4.1", text);
        Assert.Contains("Install kind: installed", text);
        Assert.Contains("Windows: 10.0.26100.4652", text);
        Assert.Contains("Architecture: X64", text);
        Assert.Contains("Language: de", text);
        Assert.Contains("Theme: dark", text);
        Assert.Contains("Enabled sources: 14", text);
    }

    [Fact]
    public void Report_says_portable_for_a_portable_copy()
    {
        var text = ProblemReport.BuildClipboardText(Input() with { Portable = true });

        Assert.Contains("Install kind: portable", text);
    }

    [Fact]
    public void Report_contains_no_user_profile_path()
    {
        var text = ProblemReport.BuildClipboardText(Input(
            [Failure("Tool", @"Could not write C:\Users\Someone\AppData\Local\Temp\tool.msi")],
            [@"10:00:00 W copy C:\Users\Someone\Documents\a.txt not found"]));

        Assert.DoesNotContain("Someone", text);
        Assert.Contains("%USERPROFILE%", text);
        Assert.Contains("Tool", text);
        Assert.Contains("not found", text);
    }

    /// <summary>The report ends up in a public issue: the user name outside the profile folder and the machine name go the way the diagnostics bundle hides them.</summary>
    [Fact]
    public void Report_hides_the_user_name_outside_the_profile_and_the_machine_name()
    {
        var user = Environment.UserName;
        var machine = Environment.MachineName;
        Assert.True(user.Length >= 3 && machine.Length >= 3, "the scrub ignores names shorter than three characters");

        var text = ProblemReport.BuildClipboardText(Input(
            [Failure("Tool", $@"Could not reach {machine} for D:\{user}\tool.msi")],
            [$@"10:00:00 W Cleanup: could not read D:\{user}\Projects\x on {machine}"]));

        Assert.DoesNotContain(user, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(machine, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"D:\%USERNAME%\Projects\x", text);
        Assert.Contains("%COMPUTERNAME%", text);
    }

    [Fact]
    public void Report_keeps_to_three_failures_and_twenty_log_lines()
    {
        var failures = Enumerable.Range(1, 5).Select(n => Failure($"Pkg{n}", "boom")).ToList();
        var lines = Enumerable.Range(1, 30).Select(n => $"10:00:{n:00} W line{n}.").ToList();

        var text = ProblemReport.BuildClipboardText(Input(failures, lines));

        Assert.Contains("Pkg3", text);
        Assert.DoesNotContain("Pkg4", text);
        Assert.Contains("line30.", text);
        Assert.Contains("line11.", text);
        Assert.DoesNotContain("line10.", text);
    }

    [Fact]
    public void Report_says_none_when_nothing_failed()
    {
        var text = ProblemReport.BuildClipboardText(Input());

        Assert.Equal(2, text.Split("  none").Length - 1);
    }

    [Fact]
    public void Issue_url_carries_only_the_version()
    {
        var url = ProblemReport.IssueUrl("2.4.1+abc");

        Assert.Equal($"{SettingsViewModel.RepositoryUrl}/issues/new", url.GetLeftPart(UriPartial.Path));
        Assert.Equal("?title=Problem%20in%202.4.1%2Babc", url.Query);
        Assert.Equal(string.Empty, url.Fragment);
    }

    [Fact]
    public void Recent_problems_read_only_warnings_and_errors_newest_last()
    {
        var today = DateTime.Now.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        File.WriteAllLines(Path.Combine(_tempDir, today + ".log"),
        [
            "08:00:01 I app started",
            "08:00:02 W scan source slow",
            "08:00:03 I inst fine",
            "08:00:04 E install failed",
            "08:00:05 I inst WARNING in the middle of an info line",
        ]);

        var lines = new LoggingService(_tempDir).ReadRecentProblems(20);

        Assert.Equal(2, lines.Count);
        Assert.EndsWith("08:00:02 W scan source slow", lines[0]);
        Assert.EndsWith("08:00:04 E install failed", lines[1]);
    }

    [Fact]
    public void Recent_problems_keep_the_newest_when_there_are_more_than_asked_for()
    {
        var today = DateTime.Now.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        File.WriteAllLines(Path.Combine(_tempDir, today + ".log"),
            Enumerable.Range(1, 10).Select(n => $"08:00:{n:00} W warning {n}"));

        var lines = new LoggingService(_tempDir).ReadRecentProblems(3);

        Assert.Equal(3, lines.Count);
        Assert.EndsWith("warning 8", lines[0]);
        Assert.EndsWith("warning 10", lines[2]);
    }

    [Fact]
    public void The_report_copies_first_and_then_opens_the_issue_page()
    {
        var steps = new List<string>();
        string? copied = null;

        var outcome = ProblemReport.Report(text => { steps.Add("copy"); copied = text; }, url => steps.Add("open " + url));

        Assert.Equal(ProblemReportOutcome.Copied, outcome);
        Assert.Equal(2, steps.Count);
        Assert.Equal("copy", steps[0]);
        Assert.StartsWith("open " + SettingsViewModel.RepositoryUrl + "/issues/new?title=", steps[1]);
        Assert.Contains("App version:", copied);
    }

    [Fact]
    public void A_held_clipboard_is_reported_and_the_page_still_opens()
    {
        string? opened = null;

        var outcome = ProblemReport.Report(_ => throw new ExternalException("held open"), url => opened = url);

        Assert.Equal(ProblemReportOutcome.CopyFailed, outcome);
        Assert.NotNull(opened);
    }

    [Fact]
    public void The_help_window_button_reports_the_outcome()
    {
        var viewModel = new HelpViewModel(HelpTopic.Main, new LoggingService(_ => { }));
        try
        {
            string? opened = null;
            viewModel.UrlOpener = url => opened = url;

            viewModel.ClipboardWriter = _ => { };
            viewModel.ReportProblemCommand.Execute(null);
            Assert.True(viewModel.ReportCopied);
            Assert.False(viewModel.ReportCopyFailed);
            Assert.NotNull(opened);

            viewModel.ClipboardWriter = _ => throw new ExternalException("held open");
            viewModel.ReportProblemCommand.Execute(null);
            Assert.False(viewModel.ReportCopied);
            Assert.True(viewModel.ReportCopyFailed);
            Assert.True(viewModel.ReportProblemAvailable);
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    [Fact]
    public void The_about_button_reports_the_outcome()
    {
        var logging = new LoggingService(_ => { });
        var settingsPath = Path.Combine(_tempDir, "settings.json");
        var viewModel = new SettingsViewModel(
            new SettingsService(logging, settingsPath), logging, new ThemeService(), new AutostartService(logging));
        string? opened = null;
        viewModel.UrlOpener = url => opened = url;
        viewModel.ClipboardWriter = _ => { };

        viewModel.ReportProblemCommand.Execute(null);

        Assert.True(viewModel.ReportCopied);
        Assert.False(viewModel.ReportCopyFailed);
        Assert.NotNull(opened);
    }
}
