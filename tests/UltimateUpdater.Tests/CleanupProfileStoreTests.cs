using UltimateUpdater.Resources;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The user's cleanup profiles live in settings.json, so they get their own suite: what is saved comes back, a
/// built-in name can never be taken over, a hand-damaged file is repaired, and the one-time move of the old saved
/// selection into a profile runs exactly once.
/// </summary>
[Collection("UiLanguage")]
public class CleanupProfileStoreTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("uu-profiles-test-").FullName;
    private readonly LoggingService _logging = new();

    private string SettingsPath => Path.Combine(_tempDir, "settings.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private SettingsService NewSettings() => new(_logging, SettingsPath);

    private CleanupProfileStore NewStore(SettingsService settings) => new(settings, _logging);

    private static CleanupTarget Row(
        string id, bool defaultEnabled = true, CleanupKind kind = CleanupKind.Directories,
        CleanupRiskLevel risk = CleanupRiskLevel.Safe) =>
        new(id, "x", "y", kind, defaultEnabled, risk, "z");

    private static IReadOnlyList<CleanupTarget> Catalog() =>
    [
        Row("user-temp"),
        Row("windows-temp"),
        Row("memory-dumps", defaultEnabled: false, risk: CleanupRiskLevel.Considered),
        Row("recycle-bin", defaultEnabled: false, kind: CleanupKind.RecycleBin, risk: CleanupRiskLevel.Considered),
    ];

    [Fact]
    public void Save_then_reload_round_trips_name_and_selection()
    {
        var settings = NewSettings();
        var saved = NewStore(settings).Save("  Weekly  ", new Dictionary<string, bool> { ["user-temp"] = true, ["memory-dumps"] = false });

        var reloaded = NewStore(NewSettings());
        var found = Assert.Single(reloaded.All(), p => p.Id == saved.Id);

        Assert.StartsWith(CleanupProfileIds.UserPrefix, found.Id);
        Assert.Equal("Weekly", found.Name);
        Assert.True(found.Selection["user-temp"]);
        Assert.False(found.Selection["memory-dumps"]);
        Assert.NotEqual(default, found.CreatedAt);
    }

    [Fact]
    public void A_name_is_cut_to_forty_characters_and_an_empty_one_is_refused()
    {
        var store = NewStore(NewSettings());

        var profile = store.Save(new string('a', 70), new Dictionary<string, bool>());

        Assert.Equal(CleanupProfileStore.MaxNameLength, profile.Name.Length);
        Assert.Throws<ArgumentException>(() => store.Save("   ", new Dictionary<string, bool>()));
    }

    [Fact]
    public void A_built_in_name_cannot_be_saved_or_deleted()
    {
        var store = NewStore(NewSettings());
        var empty = new Dictionary<string, bool>();

        Assert.Throws<ArgumentException>(() => store.Save("Standard", empty));
        Assert.Throws<ArgumentException>(() => store.Save("THOROUGH", empty));
        Assert.Throws<ArgumentException>(() => store.Save(Strings.Get("CleanupProfileStandard"), empty));
        Assert.Throws<ArgumentException>(() => store.Save(Strings.Get("CleanupProfileThorough").ToUpperInvariant(), empty));
        Assert.False(store.Delete(CleanupProfileIds.Standard));
        Assert.False(store.Delete(CleanupProfileIds.Thorough));
        Assert.Equal(2, store.All().Count);
    }

    [Fact]
    public void A_built_in_name_of_another_app_language_is_refused_too()
    {
        // The German name is no built-in name of the English UI, but a profile saved under it would collide after a language switch.
        Assert.True(CleanupProfileStore.IsBuiltInName("Gr\u00fcndlich"));
        Assert.True(CleanupProfileStore.IsBuiltInName("GR\u00dcNDLICH"));
        Assert.Throws<ArgumentException>(() => NewStore(NewSettings()).Save("Gr\u00fcndlich", new Dictionary<string, bool>()));

        foreach (var language in UltimateUpdater.Services.App.LocalizationService.SupportedLanguages)
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Assert.True(CleanupProfileStore.IsBuiltInName(Strings.Get("CleanupProfileStandard", culture)), language);
            Assert.True(CleanupProfileStore.IsBuiltInName(Strings.Get("CleanupProfileThorough", culture)), language);
        }
        Assert.False(CleanupProfileStore.IsBuiltInName("My own profile"));
    }

    [Fact]
    public void The_built_ins_come_first_and_user_profiles_follow_by_name()
    {
        var store = NewStore(NewSettings());
        store.Save("Zeta", new Dictionary<string, bool>());
        store.Save("alpha", new Dictionary<string, bool>());

        var all = store.All();

        Assert.Equal(CleanupProfileIds.Standard, all[0].Id);
        Assert.Equal(CleanupProfileIds.Thorough, all[1].Id);
        Assert.Equal(new[] { "alpha", "Zeta" }, all.Skip(2).Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Saving_an_existing_name_overwrites_that_profile()
    {
        var store = NewStore(NewSettings());
        var first = store.Save("Mine", new Dictionary<string, bool> { ["user-temp"] = true });

        var second = store.Save("mine", new Dictionary<string, bool> { ["windows-temp"] = true });

        Assert.Equal(first.Id, second.Id);
        var only = Assert.Single(store.All().Skip(2));
        Assert.True(only.Selection.ContainsKey("windows-temp"));
        Assert.False(only.Selection.ContainsKey("user-temp"));
    }

    [Fact]
    public void Find_matches_id_then_name_case_insensitively()
    {
        var store = NewStore(NewSettings());
        var mine = store.Save("Weekly Clean", new Dictionary<string, bool>());

        Assert.Equal(CleanupProfileIds.Thorough, store.Find("thorough")?.Id);
        Assert.Equal(CleanupProfileIds.Thorough, store.Find(Strings.Get("CleanupProfileThorough").ToUpperInvariant())?.Id);
        Assert.Equal(mine.Id, store.Find(mine.Id)?.Id);
        Assert.Equal(mine.Id, store.Find("weekly clean")?.Id);
        Assert.Null(store.Find("nothing like it"));
        Assert.Null(store.Find(""));
        Assert.Null(store.Find(null));
    }

    [Fact]
    public void Deleting_the_last_used_profile_sends_the_last_used_id_back_to_Standard()
    {
        var store = NewStore(NewSettings());
        var mine = store.Save("Mine", new Dictionary<string, bool>());
        store.MarkUsed(mine.Id);
        Assert.Equal(mine.Id, store.LastUsedId);

        Assert.True(store.Delete(mine.Id));

        Assert.Equal(CleanupProfileIds.Standard, store.LastUsedId);
        Assert.False(store.Delete(mine.Id));
    }

    [Fact]
    public void Last_used_survives_a_reload_and_an_unknown_id_is_ignored()
    {
        var store = NewStore(NewSettings());
        store.MarkUsed(CleanupProfileIds.Thorough);
        store.MarkUsed("user:does-not-exist");

        Assert.Equal(CleanupProfileIds.Thorough, NewStore(NewSettings()).LastUsedId);
    }

    [Fact]
    public void Reset_clears_profiles_and_last_used()
    {
        var settings = NewSettings();
        var store = NewStore(settings);
        var mine = store.Save("Mine", new Dictionary<string, bool>());
        store.MarkUsed(mine.Id);
        settings.Current.CleanupSelectionMigrated = true;

        settings.Reset();

        Assert.Empty(settings.Current.CleanupProfiles);
        Assert.Equal(CleanupProfileIds.Standard, settings.Current.CleanupLastProfileId);
        Assert.False(settings.Current.CleanupSelectionMigrated);
    }

    [Fact]
    public void Normalize_repairs_null_and_drops_nameless_profiles()
    {
        File.WriteAllText(SettingsPath, """
            {
              "cleanupProfiles": [
                null,
                { "id": "", "name": "no id", "selection": {} },
                { "id": "user:a", "name": "  ", "selection": {} },
                { "id": "thorough", "name": "stored built-in", "selection": {} },
                { "id": "user:b", "name": "Kept", "selection": null },
                { "id": "user:b", "name": "Twin", "selection": {} }
              ],
              "cleanupLastProfileId": "user:gone"
            }
            """);

        var settings = NewSettings();

        var kept = Assert.Single(settings.Current.CleanupProfiles);
        Assert.Equal("Kept", kept.Name);
        Assert.NotNull(kept.Selection);
        Assert.Equal(CleanupProfileIds.Standard, settings.Current.CleanupLastProfileId);
    }

    [Fact]
    public void Normalize_repairs_a_null_profile_list()
    {
        File.WriteAllText(SettingsPath, "{\"cleanupProfiles\":null,\"cleanupLastProfileId\":null}");

        var settings = NewSettings();

        Assert.NotNull(settings.Current.CleanupProfiles);
        Assert.Empty(settings.Current.CleanupProfiles);
        Assert.Equal(CleanupProfileIds.Standard, settings.Current.CleanupLastProfileId);
    }

    [Fact]
    public void ResolveSelection_wraps_the_rules_for_built_in_and_user_profiles()
    {
        var store = NewStore(NewSettings());
        var catalog = Catalog();
        var mine = store.Save("Mine", new Dictionary<string, bool> { ["memory-dumps"] = true, ["user-temp"] = false });

        Assert.Equal(new[] { "user-temp", "windows-temp" }, store.ResolveSelection(CleanupProfileIds.Standard, catalog).Order().ToArray());
        Assert.Equal(new[] { "memory-dumps" }, store.ResolveSelection(mine.Id, catalog).ToArray());
    }

    [Fact]
    public void Migration_turns_a_custom_selection_into_My_selection_once()
    {
        var settings = NewSettings();
        settings.Current.CleanupSelection["user-temp"] = false;
        settings.Current.CleanupSelection["memory-dumps"] = true;
        var store = NewStore(settings);

        Assert.True(store.MigrateLegacySelection(Catalog()));

        var profile = Assert.Single(settings.Current.CleanupProfiles);
        Assert.Equal(Strings.Get("CleanupProfileMigratedName"), profile.Name);
        Assert.False(profile.Selection["user-temp"]);
        Assert.True(profile.Selection["memory-dumps"]);
        Assert.True(profile.Selection["windows-temp"]);
        Assert.False(profile.Selection["recycle-bin"]);
        Assert.Equal(profile.Id, store.LastUsedId);
        Assert.Empty(settings.Current.CleanupSelection);
        Assert.True(settings.Current.CleanupSelectionMigrated);

        // The window may write the old selection again; a second run must not create a second profile.
        settings.Current.CleanupSelection["user-temp"] = false;
        Assert.False(store.MigrateLegacySelection(Catalog()));
        Assert.Single(settings.Current.CleanupProfiles);
        Assert.True(NewSettings().Current.CleanupSelectionMigrated);
    }

    [Fact]
    public void Migration_skips_a_selection_equal_to_Standard()
    {
        var settings = NewSettings();
        settings.Current.CleanupSelection["user-temp"] = true;
        settings.Current.CleanupSelection["windows-temp"] = true;
        settings.Current.CleanupSelection["memory-dumps"] = false;

        var created = NewStore(settings).MigrateLegacySelection(Catalog());

        Assert.False(created);
        Assert.Empty(settings.Current.CleanupProfiles);
        Assert.Equal(CleanupProfileIds.Standard, settings.Current.CleanupLastProfileId);
        Assert.Empty(settings.Current.CleanupSelection);
        Assert.True(settings.Current.CleanupSelectionMigrated);
    }

    [Fact]
    public void Migration_with_no_saved_selection_only_sets_the_flag()
    {
        var settings = NewSettings();

        Assert.False(NewStore(settings).MigrateLegacySelection(Catalog()));

        Assert.Empty(settings.Current.CleanupProfiles);
        Assert.True(settings.Current.CleanupSelectionMigrated);
    }
}
