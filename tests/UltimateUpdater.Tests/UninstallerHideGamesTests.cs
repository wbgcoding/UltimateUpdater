using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

/// <summary>The uninstaller's "Hide games" switch: off by default, kept in the settings, counts the games of the tab, never hides a ticked game.</summary>
[Collection("UiLanguage")]
public class UninstallerHideGamesTests
{
    private static UninstallListing Game(string name, bool runnable = true)
    {
        var listing = Listing(name, CleanupRiskLevel.Safe, UninstallRiskReason.Game, runnable: runnable);
        return listing with { Entry = listing.Entry with { IsGame = true } };
    }

    private static async Task<UninstallerViewModel> LoadedAsync(params UninstallListing[] listings)
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = new UninstallerViewModel(new FakeBackend(listings), new LoggingService());
        await viewModel.LoadAsync();
        return viewModel;
    }

    [Fact]
    public async Task Games_are_shown_by_default_and_the_switch_hides_and_returns_them()
    {
        var vm = await LoadedAsync(Listing("Editor"), Game("Apex Legends"), Game("Skate"));

        Assert.False(vm.HideGames);
        Assert.Equal(["Apex Legends", "Editor", "Skate"], vm.ActiveSection.Rows.Select(row => row.Name).Order());

        vm.HideGames = true;

        Assert.Equal(["Editor"], vm.ActiveSection.Rows.Select(row => row.Name));
        Assert.Equal("Hide games (2)", vm.HideGamesText);

        vm.HideGames = false;

        Assert.Equal(3, vm.ActiveSection.Rows.Count);
        Assert.Equal("Hide games (2)", vm.HideGamesText);
    }

    [Fact]
    public async Task A_ticked_game_stays_visible_while_the_switch_is_on()
    {
        var vm = await LoadedAsync(Listing("Editor"), Game("Apex Legends"), Game("Skate"));
        vm.AllRows.Single(row => row.Name == "Apex Legends").IsSelected = true;

        vm.HideGames = true;

        Assert.Equal(["Apex Legends", "Editor"], vm.ActiveSection.Rows.Select(row => row.Name).Order());
    }

    [Fact]
    public async Task The_count_follows_the_search_and_the_active_tab()
    {
        var vm = await LoadedAsync(Listing("Editor"), Game("Apex Legends"), Game("Skate"), Listing("Intel Wifi", kind: UninstallEntryKind.Driver));

        vm.SearchText = "ska";

        Assert.Equal("Hide games (1)", vm.HideGamesText);

        vm.SearchText = string.Empty;
        vm.ActiveSection = vm.Sections.Single(section => section.Kind == UninstallSection.Drivers);

        Assert.Equal("Hide games (0)", vm.HideGamesText);
    }

    [Fact]
    public async Task The_two_filters_work_together_and_the_empty_text_stays_the_unavailable_one_only_for_that_filter()
    {
        var vm = await LoadedAsync(Listing("Editor"), Game("Apex Legends"), Game("Locked", runnable: false));

        vm.HideGames = true;

        Assert.Equal(["Editor"], vm.ActiveSection.Rows.Select(row => row.Name));
        Assert.Equal(1, vm.HiddenUnavailableCount);
        Assert.False(vm.EmptyBecauseFiltered);

        vm.HideUnavailable = false;

        Assert.Equal(["Editor"], vm.ActiveSection.Rows.Select(row => row.Name));
    }

    [Fact]
    public async Task The_choice_is_kept_in_the_settings_and_the_factory_reset_clears_it()
    {
        LocalizationService.Instance.Apply("en");
        var path = Path.Combine(AppPaths.DataDirectory, "games-" + Guid.NewGuid().ToString("N"), "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var settings = new SettingsService(new LoggingService(), path);
            var vm = new UninstallerViewModel(new FakeBackend(Listing("A"), Game("G")), new LoggingService()) { Settings = settings };
            await vm.LoadAsync();

            vm.HideGames = true;
            settings.Flush();

            Assert.True(new SettingsService(new LoggingService(), path).Current.UninstallerHideGames);
            Assert.False(new AppSettings().UninstallerHideGames);

            settings.Reset();

            Assert.False(settings.Current.UninstallerHideGames);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public async Task A_tab_with_only_hidden_games_says_so_and_the_button_brings_them_back()
    {
        var vm = await LoadedAsync(Game("Apex Legends"), Game("Skate"));
        Assert.False(vm.EmptyBecauseGamesHidden);

        vm.HideGames = true;

        Assert.True(vm.ShowsEmptyText);
        Assert.True(vm.EmptyBecauseGamesHidden);
        Assert.False(vm.EmptyBecauseFiltered);
        Assert.Equal("Only games are here, and they are hidden.", vm.EmptyText);
        Assert.False(vm.HasEmptyHint);

        vm.ShowGamesCommand.Execute(null);

        Assert.False(vm.HideGames);
        Assert.False(vm.EmptyBecauseGamesHidden);
        Assert.Equal(2, vm.ActiveSection.Rows.Count);
    }

    [Fact]
    public async Task A_search_that_matches_nothing_is_not_blamed_on_the_games_filter()
    {
        var vm = await LoadedAsync(Listing("Editor"), Game("Apex Legends"));
        vm.HideGames = true;
        vm.SearchText = "nothing like this";

        Assert.True(vm.ShowsEmptyText);
        Assert.False(vm.EmptyBecauseGamesHidden);
        Assert.Equal("No program matches the search.", vm.EmptyText);
    }

    [Fact]
    public async Task A_tab_that_still_has_a_normal_row_shows_no_empty_text()
    {
        var vm = await LoadedAsync(Listing("Editor"), Game("Apex Legends"));

        vm.HideGames = true;

        Assert.False(vm.ShowsEmptyText);
        Assert.False(vm.EmptyBecauseGamesHidden);
    }
}
