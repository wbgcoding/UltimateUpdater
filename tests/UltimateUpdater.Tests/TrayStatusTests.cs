namespace UltimateUpdater.Tests;

/// <summary>The tray's count line and tooltip follow the numbers and the language.</summary>
[Collection("UiLanguage")]
public sealed class TrayStatusTests
{
    private static string Text(string key) => LocalizationService.Instance[key];

    [Fact]
    public void Tray_summary_text_matches_counts()
    {
        Assert.Equal(Text("TrayCountNotChecked"), TrayStatus.NotChecked.Summary());
        Assert.Equal(Text("TrayCountNotChecked"), new TrayStatus(false, 3, 1).Summary());
        Assert.Equal(Text("TrayCountNone"), new TrayStatus(true, 0, 0).Summary());
        Assert.Equal(Text("TrayCountLineOne"), new TrayStatus(true, 1, 0).Summary());
        Assert.Equal(string.Format(Text("TrayCountLine"), 7), new TrayStatus(true, 7, 0).Summary());
        Assert.Equal(string.Format(Text("TrayCountCritical"), 5, 1), new TrayStatus(true, 5, 1).Summary());
        // A single critical update is still a count of one with a critical part, not the plain singular.
        Assert.Equal(string.Format(Text("TrayCountCritical"), 1, 1), new TrayStatus(true, 1, 1).Summary());
    }

    [Fact]
    public void Tooltip_never_exceeds_127_characters()
    {
        var shapes = new[]
        {
            TrayStatus.NotChecked,
            new TrayStatus(true, 0, 0),
            new TrayStatus(true, 1, 0),
            new TrayStatus(true, 2_147_483_647, 2_147_483_647),
            new TrayStatus(true, 12, 3, 123_456, 2_147_483_647),
        };

        try
        {
            foreach (var language in LocalizationService.SupportedLanguages)
            {
                LocalizationService.Instance.Apply(language);
                foreach (var status in shapes)
                {
                    var tooltip = status.Tooltip(Text("AppTitle"));
                    Assert.True(tooltip.Length <= TrayStatus.MaxTooltipLength, $"{language}: {tooltip.Length} characters");
                    Assert.StartsWith(Text("AppTitle"), tooltip);
                }
            }
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }

    [Fact]
    public void A_long_tooltip_is_cut_at_a_word_boundary()
    {
        var text = "Ultimate Updater\n" + string.Join(' ', Enumerable.Repeat("update", 40));

        var cut = TrayStatus.Fit(text);

        Assert.True(cut.Length <= TrayStatus.MaxTooltipLength);
        Assert.EndsWith("update", cut);
        Assert.StartsWith("Ultimate Updater\n", cut);
        Assert.Equal(text[..cut.Length], cut);
    }

    [Fact]
    public void Tooltip_shows_the_install_progress_while_a_run_installs()
    {
        var tooltip = new TrayStatus(true, 7, 1, 2, 7).Tooltip("Ultimate Updater");

        Assert.Equal("Ultimate Updater\n" + string.Format(Text("TrayTooltipInstalling"), 3, 7), tooltip);
    }

    [Fact]
    public void Tooltip_follows_the_language()
    {
        var status = new TrayStatus(true, 5, 1);
        try
        {
            LocalizationService.Instance.Apply("en");
            using var tray = new TrayIconService(new LoggingService());
            tray.SetStatus(status);
            var english = tray.TooltipText;
            Assert.Contains("5 updates available", english);

            LocalizationService.Instance.Apply("de");
            tray.RefreshLocalization();
            var german = tray.TooltipText;

            Assert.Contains("5 Updates verfügbar", german);
            Assert.NotEqual(english, german);
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }
}
