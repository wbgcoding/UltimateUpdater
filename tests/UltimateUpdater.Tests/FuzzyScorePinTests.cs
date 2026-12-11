using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.Tests;

/// <summary>
/// Pins what the fuzzy search library returns today, so a library update cannot silently change which rows the
/// update table or the settings search show. The score may drift by <see cref="ScoreTolerance"/> points, the
/// shown or hidden decision may not move at all.
/// </summary>
public class FuzzyScorePinTests
{
    private const int ScoreTolerance = 2;

    // query, candidate, expected Score (UpdateFilter.Score), shown in the update table (MatchesQuery on the name),
    // found by the settings search (the candidate as the title of one entry, threshold 75). Recorded on 6.0.2.
    public static TheoryData<string, string, int, bool, bool> Pairs => new()
    {
        { "firefox", "Mozilla Firefox", 100, true, true },
        { "Mozilla Firefox", "Mozilla Firefox", 100, true, true },
        { "FIREFOX", "Mozilla Firefox", 100, true, true },
        { "firef", "Mozilla Firefox", 100, true, true },
        { "mozilla", "Mozilla Firefox", 100, true, true },
        { "firefx", "Mozilla Firefox", 83, true, true },
        { "mozila firefox", "Mozilla Firefox", 93, true, true },
        { "chrome", "Google Chrome", 100, true, true },
        { "crhome", "Google Chrome", 83, true, true },
        { "gogle chrome", "Google Chrome", 96, true, true },
        { "visual studio", "Microsoft Visual Studio Community 2022", 100, true, true },
        { "visual studo", "Microsoft Visual Studio Community 2022", 92, true, true },
        { "studio code", "Microsoft Visual Studio Code", 100, true, true },
        { "7-zip 24.08", "7-Zip 24.08 (x64)", 100, true, true },
        { "7-zip", "7-Zip 24.08 (x64)", 100, true, true },
        { "7zip", "7-Zip 24.08 (x64)", 75, false, true },
        { "24.08", "7-Zip 24.08 (x64)", 100, true, true },
        { "24.09", "7-Zip 24.08 (x64)", 80, true, true },
        { "python 3.12", "Python 3.12.4", 100, true, true },
        { "pyhton 3.12", "Python 3.12.4", 91, true, true },
        { "notepad++", "Notepad++ 8.6.9", 100, true, true },
        { "notepad", "Notepad++ 8.6.9", 100, true, true },
        { "eslint", "winget", 67, true, false },
        { "eslint", "ESLint", 100, true, true },
        { "git", "Security Intelligence Update for Microsoft Defender Antivirus", 67, false, false },
        { "defender", "Security Intelligence Update for Microsoft Defender Antivirus", 100, true, true },
        { "defendr antivirus", "Security Intelligence Update for Microsoft Defender Antivirus", 94, true, true },
        { "grafikkarten", "Grafikkartentreiber", 100, true, true },
        { "grafiktreiber", "Grafikkartentreiber", 70, true, true },
        { "prüfen", "Nach Updates prüfen", 100, true, true },
        { "prufen", "Nach Updates prüfen", 83, true, true },
        { "strasse", "Straße", 80, true, true },
        { "wiederherstelungspunkt", "Wiederherstellungspunkt", 95, true, true },
        { "restore", "Create a restore point before installing", 100, true, true },
        { "restore pont", "Create a restore point before installing", 92, true, true },
        { "", "Mozilla Firefox", 0, true, false },
        { "   ", "Mozilla Firefox", 0, true, false },
        { "firefox", "", 0, false, false },
        { "rs", "restore", 67, false, false },
        { "zzzzqq", "Mozilla Firefox", 22, false, false },
        { "microsoft.visualstudio.2022.community", "Microsoft.VisualStudio.2022.Community", 100, true, true },
        { "nodejs lts", "OpenJS.NodeJS.LTS", 90, true, true },
        { "telegram", "Telegram Desktop", 100, true, true },
        { "discord", "Disc Golf Beta", 73, true, false },
        { "steam", "Steam Client Bootstrapper", 100, true, true },
        { "this is a very long search phrase about nothing", "Mozilla Firefox", 33, false, false },
        { "adobe acrobat reader", "Adobe Acrobat Reader DC (64-bit) - German with a very long suffix for the test", 100, true, true },
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Pair_keeps_its_score_and_both_filter_decisions(string query, string candidate, int score, bool shown, bool found)
    {
        Assert.InRange(UpdateFilter.Score(query, candidate), score - ScoreTolerance, score + ScoreTolerance);
        Assert.Equal(shown, UpdateFilter.MatchesQuery(query, candidate, ""));
        var entries = new[] { new SettingsSearchEntry("Section", candidate, "", new object()) };
        Assert.Equal(found, SettingsSearchIndex.Search(entries, query).Count == 1);
    }
}
