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
}
