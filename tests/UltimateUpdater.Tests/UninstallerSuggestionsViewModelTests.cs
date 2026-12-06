using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

/// <summary>The suggestions of the uninstaller window: the "Suggested" filter, what the kind entries do and that a dismissal sticks.</summary>
[Collection("UiLanguage")]
public class UninstallerSuggestionsViewModelTests
{
    private const long GB = 1024L * 1024 * 1024;
    private const string Uninstall = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\";

    private static UninstallListing Steam(string name, long size, int appId = 7, bool emptyFolder = false) =>
        Listing(name, size: size) with
        {
            Entry = Listing(name, size: size).Entry with
            {
                Key = Uninstall + "Steam App " + appId,
                InstallLocation = $@"D:\Steam\steamapps\common\{name}",
                InstallFolderEmpty = emptyFolder,
            },
        };

    private static UninstallListing Ea(string name, long size) =>
        Listing(name, size: size) with
        {
            Entry = Listing(name, size: size).Entry with
            {
                Key = Uninstall + "{D7FBF176-1111-2222-3333-444455556666}",
                InstallLocation = $@"D:\EA Games\{name}",
            },
        };

    private static async Task<UninstallerViewModel> LoadAsync(
        Func<IReadOnlyList<InstalledProgramEntry>, CancellationToken, IReadOnlyDictionary<string, DateTime>>? reader,
        params UninstallListing[] listings)
    {
        LocalizationService.Instance.Apply("en");
        var vm = new UninstallerViewModel(new FakeBackend(listings), new LoggingService())
        {
            PostToUi = action => action(),
            UsageReader = reader,
            UtcNow = () => new DateTime(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc),
        };
        await vm.LoadAsync();
        await vm.SuggestionsReady;
        return vm;
    }

    [Fact]
    public async Task Nothing_is_suggested_when_nothing_is_worth_it_and_the_entries_stay_out_of_the_menu()
    {
        var vm = await LoadAsync(null, Listing("Small", size: 10 * 1024 * 1024));

        Assert.False(vm.HasSuggestions);
        Assert.Equal(0, vm.SuggestedCount);
        Assert.Empty(vm.Suggestions);
        Assert.Empty(vm.SuggestionKinds);
    }

    [Fact]
    public async Task A_duplicate_is_suggested_without_any_usage_data_and_the_count_counts_the_suggestions()
    {
        var vm = await LoadAsync(null, Steam("Apex Legends", 72 * GB), Ea("Apex Legends", 104 * GB));

        var line = Assert.Single(vm.Suggestions);
        Assert.True(vm.HasSuggestions);
        Assert.True(line.IsShowAction);
        Assert.Equal(2, line.Rows.Count);
        Assert.Equal(1, vm.SuggestedCount);
        Assert.Equal([(UninstallSuggestionKind.DuplicateInstall, 1)], vm.SuggestionKinds);
    }

    [Fact]
    public async Task An_unused_program_appears_once_the_usage_read_has_finished()
    {
        var big = Listing("Old Editor", size: 2 * GB);
        var vm = await LoadAsync(
            (_, _) => new Dictionary<string, DateTime> { [big.Entry.Key] = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            big);

        var line = Assert.Single(vm.Suggestions);
        Assert.False(line.IsShowAction);
        Assert.Equal("Old Editor", line.Name);
    }

    [Fact]
    public async Task A_usage_read_that_throws_leaves_no_unused_suggestions_and_does_not_crash()
    {
        var vm = await LoadAsync((_, _) => throw new InvalidOperationException("registry unreadable"), Listing("Old Editor", size: 2 * GB));

        Assert.False(vm.HasSuggestions);
    }

    [Fact]
    public async Task Select_ticks_the_row_of_an_unused_program()
    {
        var big = Listing("Old Editor", size: 2 * GB);
        var vm = await LoadAsync((_, _) => new Dictionary<string, DateTime> { [big.Entry.Key] = DateTime.UnixEpoch }, big);

        vm.SelectSuggestion(vm.Suggestions[0]);

        Assert.True(vm.AllRows.Single().IsSelected);
    }

    [Fact]
    public async Task Show_on_a_duplicate_ticks_nothing_but_switches_to_its_tab_highlights_both_rows_and_asks_the_window_to_scroll()
    {
        var vm = await LoadAsync(null, Steam("Apex Legends", 72 * GB), Ea("Apex Legends", 104 * GB));
        vm.ActiveSection = vm.Sections[2];

        IReadOnlyList<UninstallRowViewModel>? revealed = null;
        vm.RowsRevealRequested += rows => revealed = rows;

        vm.SelectSuggestion(vm.Suggestions[0]);

        Assert.All(vm.AllRows, row => Assert.False(row.IsSelected));
        Assert.All(vm.AllRows, row => Assert.True(row.IsHighlighted));
        Assert.Same(vm.Sections[0], vm.ActiveSection);
        Assert.Equal(2, revealed?.Count);
    }

    [Fact]
    public async Task Dismiss_removes_the_line_remembers_the_key_and_it_stays_away_after_a_reload()
    {
        var vm = await LoadAsync(null, Steam("Apex Legends", 72 * GB), Ea("Apex Legends", 104 * GB));

        vm.DismissSuggestion(vm.Suggestions[0]);

        Assert.False(vm.HasSuggestions);

        vm.SetListings([Steam("Apex Legends", 72 * GB), Ea("Apex Legends", 104 * GB)]);
        await vm.SuggestionsReady;

        Assert.False(vm.HasSuggestions);
    }

    [Fact]
    public async Task Dismiss_writes_the_key_to_the_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), "uu-suggest-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settings = new SettingsService(new LoggingService(), path);
            var vm = await LoadAsync(null, Steam("Apex Legends", 72 * GB), Ea("Apex Legends", 104 * GB));
            vm.Settings = settings;
            vm.SetListings([Steam("Apex Legends", 72 * GB), Ea("Apex Legends", 104 * GB)]);
            await vm.SuggestionsReady;

            vm.DismissSuggestion(vm.Suggestions[0]);

            Assert.Single(settings.Current.UninstallSuggestionsDismissed);
            Assert.StartsWith("dup:", settings.Current.UninstallSuggestionsDismissed[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<UninstallerViewModel> MixedAsync()
    {
        var old = Listing("Old Editor", size: 2 * GB);
        return await LoadAsync(
            (_, _) => new Dictionary<string, DateTime> { [old.Entry.Key] = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            Steam("Apex Legends", 72 * GB), Ea("Apex Legends", 104 * GB), Steam("Hollow", 0, appId: 9, emptyFolder: true), old, Listing("Plain", size: 5 * 1024 * 1024));
    }

    [Fact]
    public async Task Suggested_filter_shows_only_suggested_rows()
    {
        var vm = await MixedAsync();
        Assert.Equal(["Apex Legends", "Apex Legends", "Hollow", "Old Editor", "Plain"], vm.ActiveSection.Rows.Select(row => row.Name).Order().ToArray());
        Assert.False(vm.ShowsSuggestedNote);

        vm.ApplyFilter(vm.Filter with { SuggestedOnly = true });

        Assert.Equal(["Apex Legends", "Apex Legends", "Hollow", "Old Editor"], vm.ActiveSection.Rows.Select(row => row.Name).Order().ToArray());
        Assert.True(vm.ShowsSuggestedNote);
        Assert.Equal(3, vm.SuggestedCount);

        vm.ApplyFilter(vm.Filter with { SuggestedOnly = false });

        Assert.Contains(vm.ActiveSection.Rows, row => row.Name == "Plain");
        Assert.False(vm.ShowsSuggestedNote);
    }

    [Fact]
    public async Task Ticking_all_of_one_kind_ticks_the_same_rows_the_card_did()
    {
        var vm = await MixedAsync();
        var expected = vm.Suggestions
            .Where(line => line.Suggestion.Kind == UninstallSuggestionKind.UnusedLarge)
            .SelectMany(line => line.Rows).ToList();

        vm.SelectSuggestionKind(UninstallSuggestionKind.UnusedLarge);

        Assert.Equal(expected, vm.AllRows.Where(row => row.IsSelected).ToList());
        Assert.Equal(["Old Editor"], vm.AllRows.Where(row => row.IsSelected).Select(row => row.Name));

        // A duplicate is never ticked for the user: the kind only reveals and highlights both copies, as "Show" did.
        vm.SelectSuggestionKind(UninstallSuggestionKind.DuplicateInstall);

        Assert.Single(vm.AllRows, row => row.IsSelected);
        Assert.Equal(2, vm.AllRows.Count(row => row.IsHighlighted));
    }

    [Fact]
    public async Task Hiding_a_kind_stores_the_dismiss_keys()
    {
        var path = Path.Combine(Path.GetTempPath(), "uu-suggest-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settings = new SettingsService(new LoggingService(), path);
            var vm = await MixedAsync();
            vm.Settings = settings;
            vm.SetListings(vm.AllRows.Select(row => row.Listing).ToList());
            await vm.SuggestionsReady;

            vm.HideSuggestionKind(UninstallSuggestionKind.EmptyEntry);

            var key = Assert.Single(settings.Current.UninstallSuggestionsDismissed);
            Assert.StartsWith("empty:", key);
            Assert.DoesNotContain(vm.SuggestionKinds, entry => entry.Kind == UninstallSuggestionKind.EmptyEntry);
            Assert.Equal(2, vm.SuggestedCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Changing_the_sensitivity_rebuilds_the_suggestions_without_a_new_read()
    {
        var reads = 0;
        var small = Listing("Small Editor", size: 250L * 1024 * 1024);
        var vm = await LoadAsync(
            (_, _) =>
            {
                reads++;
                return new Dictionary<string, DateTime> { [small.Entry.Key] = new DateTime(2026, 8, 18, 0, 0, 0, DateTimeKind.Utc) };
            },
            small);

        Assert.Equal(1, reads);
        Assert.Equal(UninstallSuggestionSensitivity.Normal, vm.SuggestionSensitivity);
        Assert.False(vm.HasSuggestions);

        vm.SetSuggestionSensitivity(UninstallSuggestionSensitivity.Eager);

        Assert.Equal(1, vm.SuggestedCount);
        Assert.Equal(1, reads);

        vm.SetSuggestionSensitivity(UninstallSuggestionSensitivity.Careful);

        Assert.False(vm.HasSuggestions);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task The_sensitivity_is_kept_in_the_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), "uu-suggest-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settings = new SettingsService(new LoggingService(), path);
            var vm = await LoadAsync(null, Listing("Plain", size: 5 * 1024 * 1024));
            vm.Settings = settings;

            vm.SetSuggestionSensitivity(UninstallSuggestionSensitivity.Eager);
            settings.Flush();

            Assert.Equal("Eager", new SettingsService(new LoggingService(), path).Current.UninstallerSuggestionSensitivity);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
