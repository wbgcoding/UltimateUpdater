using System.Globalization;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The copied report: one cleanup run as plain text, in the chosen language.</summary>
[Collection("UiLanguage")]
public class CleanupReportTextTests
{
    private static readonly DateTimeOffset When = new(new DateTime(2026, 5, 3, 14, 30, 0, DateTimeKind.Local));

    private static CleanupHistoryEntry Run(bool stopped = false, bool withGain = true) => new()
    {
        Timestamp = When,
        FreedBytes = 300L * 1024 * 1024,
        Stopped = stopped,
        FreeBefore = withGain ? 10L * 1024 * 1024 * 1024 : null,
        FreeAfter = withGain ? 10L * 1024 * 1024 * 1024 + 300L * 1024 * 1024 : null,
        Areas =
        [
            new CleanupHistoryArea { Id = "update-cache", TitleKey = "CleanupUpdateCache", FreedBytes = 40L * 1024 * 1024 },
            new CleanupHistoryArea
            {
                Id = "user-temp", TitleKey = "CleanupUserTemp", FreedBytes = 260L * 1024 * 1024, SkippedBytes = 5L * 1024 * 1024,
            },
            new CleanupHistoryArea { Id = "system-repair-sfc", TitleKey = "CleanupSystemRepairSfc", RepairResult = RepairResult.Repaired },
            new CleanupHistoryArea
            {
                Id = "all-users-temp", TitleKey = "CleanupUserTemp", NotDone = true, NoteKey = "CleanupNeedsAdminSkipped",
            },
        ],
    };

    private static string Size(string language, long mb)
    {
        LocalizationService.Instance.Apply(language);
        try
        {
            return ByteSize.Format(mb * 1024 * 1024);
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }

    private static string Report(string language, CleanupHistoryEntry entry)
    {
        LocalizationService.Instance.Apply(language);
        try
        {
            return CleanupReportText.Build(entry, LocalizationService.Instance, "C:");
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }

    private static string Date(string language)
    {
        LocalizationService.Instance.Apply(language);
        try
        {
            return When.LocalDateTime.ToString(CultureInfo.CurrentUICulture.DateTimeFormat.ShortDatePattern, CultureInfo.CurrentUICulture);
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }

    private static string When_(string language)
    {
        LocalizationService.Instance.Apply(language);
        try
        {
            return CleanupHistoryRowViewModel.FormatWhen(When);
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }

    private static string Sep(string language)
    {
        LocalizationService.Instance.Apply(language);
        try
        {
            return LocalizationService.Instance["ListSeparator"];
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }

    [Fact]
    public void The_english_report_lists_the_run_then_the_cleaned_areas_by_size_then_what_was_not_done()
    {
        var sep = Sep("en");
        var expected = string.Join(
            Environment.NewLine,
            $"{When_("en")}{sep}{Size("en", 300)} freed",
            $"C: now has {Size("en", 10 * 1024 + 300)} free (+{Size("en", 300)})",
            string.Empty,
            $"Your temporary files: {Size("en", 260)}{sep}{Size("en", 5)} in use",
            $"Windows Update cache: {Size("en", 40)}",
            $"Check system files (sfc): {Date("en")} · repaired",
            "Your temporary files: Skipped: this needs admin rights.");

        var actual = Report("en", Run());

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void The_german_report_uses_the_german_texts()
    {
        var sep = Sep("de");
        var actual = Report("de", Run());
        var lines = actual.Split(Environment.NewLine);

        Assert.Equal($"{When_("de")}{sep}{Size("de", 300)} freigegeben", lines[0]);
        Assert.Equal($"C: hat jetzt {Size("de", 10 * 1024 + 300)} frei (+{Size("de", 300)})", lines[1]);
        Assert.Equal($"Eigene temporäre Dateien: {Size("de", 260)}{sep}{Size("de", 5)} in Benutzung", lines[3]);
        Assert.Equal($"Windows-Update-Cache: {Size("de", 40)}", lines[4]);
        Assert.Equal($"Systemdateien prüfen (sfc): {Date("de")} · repariert", lines[5]);
        Assert.Equal("Eigene temporäre Dateien: Übersprungen: dafür sind Admin-Rechte nötig.", lines[6]);
    }

    [Fact]
    public void A_stopped_run_says_so_and_a_run_without_drive_figures_has_no_gain_line()
    {
        var sep = Sep("en");
        var actual = Report("en", Run(stopped: true, withGain: false));
        var lines = actual.Split(Environment.NewLine);

        Assert.Equal($"{When_("en")}{sep}{Size("en", 300)} freed{sep}stopped", lines[0]);
        Assert.Equal(string.Empty, lines[1]);
        Assert.DoesNotContain("now has", actual);
    }

    [Fact]
    public void A_drive_that_lost_space_reads_without_a_gain()
    {
        var entry = Run();
        entry.FreeAfter = entry.FreeBefore - 1024;

        var lines = Report("en", entry).Split(Environment.NewLine);

        Assert.Equal($"C: now has {ByteSize.Format(entry.FreeAfter!.Value)} free", lines[1]);
    }

    [Fact]
    public void A_run_without_areas_is_just_its_headline()
    {
        var entry = new CleanupHistoryEntry { Timestamp = When, FreedBytes = 0 };

        Assert.Single(Report("en", entry).Split(Environment.NewLine));
    }

    [Fact]
    public async Task The_row_copies_its_report_and_shows_Copied_for_a_moment()
    {
        var copied = new List<string>();
        var oldWriter = CleanupHistoryRowViewModel.ClipboardWriter;
        var oldDuration = CleanupHistoryRowViewModel.CopiedFeedbackDuration;
        CleanupHistoryRowViewModel.ClipboardWriter = copied.Add;
        CleanupHistoryRowViewModel.CopiedFeedbackDuration = TimeSpan.FromMilliseconds(30);
        LocalizationService.Instance.Apply("en");
        try
        {
            var row = new CleanupHistoryRowViewModel(Run());
            Assert.Equal("Copy this cleanup as text", row.CopyTooltip);

            var running = row.CopyReportCommand.ExecuteAsync(null);

            Assert.True(row.IsCopied);
            Assert.Equal("Copied", row.CopyTooltip);
            await running;
            Assert.False(row.IsCopied);
            Assert.Equal("Copy this cleanup as text", row.CopyTooltip);
            Assert.Equal([row.ReportText], copied);
            Assert.Contains("Windows Update cache", copied[0]);
        }
        finally
        {
            CleanupHistoryRowViewModel.ClipboardWriter = oldWriter;
            CleanupHistoryRowViewModel.CopiedFeedbackDuration = oldDuration;
        }
    }
}
