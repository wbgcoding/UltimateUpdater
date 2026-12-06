using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

/// <summary>
/// The uninstaller's filter for entries that cannot be removed, the header box over the active tab, the buttons to other
/// tabs under a search, and the footer's count and size.
/// </summary>
[Collection("UiLanguage")]
public class UninstallerFilterViewModelTests
{
    private static async Task<UninstallerViewModel> LoadedAsync(params UninstallListing[] listings)
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = new UninstallerViewModel(new FakeBackend(listings), new LoggingService());
        await viewModel.LoadAsync();
        return viewModel;
    }

    private static UninstallRowViewModel Row(UninstallerViewModel viewModel, string name) =>
        viewModel.AllRows.Single(row => row.Name == name);

    private static string TempSettingsPath() =>
        Path.Combine(AppPaths.DataDirectory, "filter-" + Guid.NewGuid().ToString("N"), "settings.json");

    [Fact]
    public async Task Entries_that_cannot_be_removed_are_hidden_by_default_and_the_switch_brings_them_back()
    {
        var vm = await LoadedAsync(
            Listing("Fine"), Listing("Own", CleanupRiskLevel.Considered, UninstallRiskReason.Own, selectable: false), Listing("NoWay", runnable: false));

        Assert.True(vm.HideUnavailable);
        Assert.Equal(["Fine"], vm.ActiveSection.Rows.Select(row => row.Name));
        Assert.Equal(2, vm.HiddenUnavailableCount);
        Assert.Equal("Hide entries that can't be removed (2)", vm.HideUnavailableText);
        Assert.Equal("1", vm.ActiveSection.CountText);

        vm.HideUnavailable = false;

        Assert.Equal(["Fine", "NoWay", "Own"], vm.ActiveSection.Rows.Select(row => row.Name));
        Assert.Equal(0, vm.HiddenUnavailableCount);
        Assert.Equal("Hide entries that can't be removed (2)", vm.HideUnavailableText);
    }

    [Fact]
    public async Task The_filter_choice_is_kept_in_the_settings()
    {
        LocalizationService.Instance.Apply("en");
        var path = TempSettingsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var settings = new SettingsService(new LoggingService(), path);
            var vm = new UninstallerViewModel(new FakeBackend(Listing("A"), Listing("NoWay", runnable: false)), new LoggingService())
            {
                Settings = settings,
            };
            await vm.LoadAsync();

            vm.HideUnavailable = false;
            settings.Flush();

            var reloaded = new SettingsService(new LoggingService(), path);
            Assert.False(reloaded.Current.UninstallerHideUnavailable);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public async Task A_tab_whose_rows_are_all_hidden_says_so_and_offers_to_show_them()
    {
        var vm = await LoadedAsync(Listing("A"), Listing("Kept update", kind: UninstallEntryKind.WindowsUpdate, runnable: false));
        vm.ShowSystemEntries = true;
        vm.ActiveSection = vm.Sections[3];

        Assert.True(vm.ShowsEmptyText);
        Assert.True(vm.EmptyBecauseFiltered);
        Assert.Equal("Nothing in this tab can be removed here, so the filter hides every entry.", vm.EmptyText);

        vm.ShowUnavailableCommand.Execute(null);

        Assert.False(vm.HideUnavailable);
        Assert.False(vm.ShowsEmptyText);
        Assert.Equal(["Kept update"], vm.ActiveSection.Rows.Select(row => row.Name));
    }

    [Fact]
    public async Task A_search_without_hits_in_the_tab_offers_the_tabs_that_have_some()
    {
        var vm = await LoadedAsync(Listing("Browser"), Listing("Intel Wifi", kind: UninstallEntryKind.Driver));

        vm.SearchText = "intel";

        Assert.True(vm.ShowsEmptyText);
        Assert.Equal("No program matches the search.", vm.EmptyText);
        Assert.Equal("Other tabs have matches:", vm.EmptyHint);
        var other = Assert.Single(vm.OtherMatches);
        Assert.Equal(UninstallSection.Drivers, other.Kind);

        vm.ShowSectionCommand.Execute(other);

        Assert.Same(other, vm.ActiveSection);
        Assert.Equal(["Intel Wifi"], vm.ActiveSection.Rows.Select(row => row.Name));
        Assert.False(vm.ShowsEmptyText);
        Assert.Empty(vm.OtherMatches);
    }

    [Fact]
    public async Task The_header_box_shows_none_some_or_all_and_works_on_the_active_tab_only()
    {
        var vm = await LoadedAsync(
            Listing("A"), Listing("B"), Listing("Risk", CleanupRiskLevel.Risky, UninstallRiskReason.Driver),
            Listing("Drv", kind: UninstallEntryKind.Driver));

        Assert.Equal(false, vm.HeaderCheckState);
        Assert.True(vm.CanUseHeaderCheck);

        Row(vm, "A").IsSelected = true;
        Assert.Null(vm.HeaderCheckState);

        vm.HeaderCheckState = true;   // the box's click
        Assert.Equal(true, vm.HeaderCheckState);
        Assert.True(Row(vm, "B").IsSelected);
        Assert.False(Row(vm, "Risk").IsSelected);
        Assert.False(Row(vm, "Drv").IsSelected);

        // A risky row ticked by hand: still all of the bulk rows are ticked, so the next click clears the tab, the risky one too.
        Row(vm, "Risk").IsSelected = true;
        Assert.Equal(true, vm.HeaderCheckState);
        vm.HeaderCheckState = false;
        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal(false, vm.HeaderCheckState);
    }

    [Fact]
    public async Task In_a_tab_of_risky_rows_only_the_header_box_never_ticks_but_clears_a_hand_tick()
    {
        var vm = await LoadedAsync(Listing("A"), Listing("Drv", CleanupRiskLevel.Risky, UninstallRiskReason.Driver, kind: UninstallEntryKind.Driver));
        vm.ShowSystemEntries = true;
        vm.ActiveSection = vm.Sections[2];

        vm.HeaderCheckState = true;
        Assert.Equal(0, vm.SelectedCount);

        Row(vm, "Drv").IsSelected = true;
        Assert.Null(vm.HeaderCheckState);
        vm.HeaderCheckState = true;
        Assert.False(Row(vm, "Drv").IsSelected);
    }

    [Fact]
    public async Task Switching_tabs_counts_the_hidden_rows_of_the_new_tab()
    {
        var vm = await LoadedAsync(Listing("A"), Listing("Kept", kind: UninstallEntryKind.WindowsUpdate, runnable: false),
            Listing("Kept too", kind: UninstallEntryKind.WindowsUpdate, runnable: false));
        Assert.Equal(0, vm.HiddenUnavailableCount);

        vm.ActiveSection = vm.Sections[3];

        Assert.Equal(2, vm.HiddenUnavailableCount);
        Assert.Equal("Hide entries that can't be removed (2)", vm.HideUnavailableText);
    }

    [Fact]
    public async Task Ticks_survive_a_tab_switch_and_the_footer_counts_every_tab_with_the_size()
    {
        var vm = await LoadedAsync(
            Listing("A", size: 1_000_000), Listing("Drv", kind: UninstallEntryKind.Driver, size: 2_000_000));
        Row(vm, "A").IsSelected = true;

        vm.ActiveSection = vm.Sections[2];
        Row(vm, "Drv").IsSelected = true;
        vm.ActiveSection = vm.Sections[0];

        Assert.Equal(2, vm.SelectedCount);
        Assert.StartsWith("2 selected · ", vm.SelectionText);
        Assert.Equal("Uninstall (2)", vm.UninstallButtonText);
        Assert.True(Row(vm, "Drv").IsSelected);
    }

    [Fact]
    public async Task Reload_merges_so_the_ticks_survive()
    {
        var vm = await LoadedAsync(Listing("A"), Listing("B"));
        Row(vm, "A").IsSelected = true;

        await vm.ReloadCommand.ExecuteAsync(null);

        Assert.True(Row(vm, "A").IsSelected);
        Assert.Equal(1, vm.SelectedCount);
    }

    [Fact]
    public async Task A_locked_row_says_why_on_its_own_line()
    {
        var vm = await LoadedAsync(Listing("NoWay", runnable: false), Listing("Fine"));

        Assert.True(Row(vm, "NoWay").HasInfo);
        Assert.Equal(Row(vm, "NoWay").UnavailableReason, Row(vm, "NoWay").InfoText);
        Assert.False(Row(vm, "Fine").HasInfo);
    }
}
