using UltimateUpdater.Services.App;

namespace UltimateUpdater.Tests;

public class SettingsSearchIndexTests
{
    private static SettingsSearchEntry Entry(string title, string text = "") => new("Section", title, text, new object());

    [Fact]
    public void Typo_finds_restore_point() => Assert.Single(SettingsSearchIndex.Search([Entry("Wiederherstellungspunkt")], "wiederherstelungspunkt"));

    [Fact]
    public void Umlauts_fold()
    {
        Assert.Single(SettingsSearchIndex.Search([Entry("prüfen")], "prufen"));
        Assert.Single(SettingsSearchIndex.Search([Entry("Straße")], "strasse"));
        Assert.Single(SettingsSearchIndex.Search([Entry("prufen")], "prüfen"));
    }

    [Fact]
    public void Text_hit_finds_an_entry_and_no_match_returns_nothing()
    {
        Assert.Single(SettingsSearchIndex.Search([Entry("backup", "restore point")], "restore"));
        Assert.Empty(SettingsSearchIndex.Search([Entry("backup", "restore point")], "zzzzqq"));
        Assert.Empty(SettingsSearchIndex.Search([Entry("backup")], "   "));
    }

    [Fact]
    public void Result_list_is_capped()
    {
        var entries = Enumerable.Range(0, 20).Select(i => Entry("restore " + i)).ToList();
        Assert.Equal(8, SettingsSearchIndex.Search(entries, "restore").Count);
    }

    [Fact]
    public void Two_letters_use_substring_only() => Assert.Empty(SettingsSearchIndex.Search([Entry("restore")], "rs"));

    [Fact]
    public void Title_hit_ranks_before_text_hit()
    {
        var title = Entry("restore point");
        var text = Entry("backup", "restore point");
        Assert.Equal([title, text], SettingsSearchIndex.Search([text, title], "restore"));
    }
}
