using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

public partial class UninstallerViewModelTests
{
    private static UninstallSectionViewModel SectionOf(UninstallerViewModel vm, UninstallSection kind) =>
        vm.Sections.Single(section => section.Kind == kind);

    [Fact]
    public async Task System_tabs_are_hidden_by_default()
    {
        var (vm, _) = await LoadedAsync(
            Listing("A"), Listing("Drv", kind: UninstallEntryKind.Driver), Listing("Upd", kind: UninstallEntryKind.WindowsUpdate));

        Assert.False(vm.ShowSystemEntries);
        Assert.True(SectionOf(vm, UninstallSection.Programs).IsVisible);
        Assert.False(SectionOf(vm, UninstallSection.Drivers).IsVisible);
        Assert.False(SectionOf(vm, UninstallSection.Updates).IsVisible);
        Assert.Equal(0, vm.VisibleCount - SectionOf(vm, UninstallSection.Programs).Rows.Count);
        Assert.Equal("Show system entries (2)", vm.ShowSystemEntriesText);
    }

    [Fact]
    public async Task Showing_system_entries_brings_the_tabs_back_and_remembers_it()
    {
        var directory = Directory.CreateTempSubdirectory("uninstaller-system-");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var logging = new LoggingService();
            var settings = new SettingsService(logging, path);
            LocalizationService.Instance.Apply("en");
            var vm = new UninstallerViewModel(
                new FakeBackend(Listing("A"), Listing("Drv", kind: UninstallEntryKind.Driver)), logging, settings);
            await vm.LoadAsync();

            vm.ShowSystemEntries = true;
            settings.Flush();

            Assert.True(SectionOf(vm, UninstallSection.Drivers).IsVisible);
            Assert.Equal(["Drv"], SectionOf(vm, UninstallSection.Drivers).Rows.Select(row => row.Name));
            Assert.Equal("Show system entries", vm.ShowSystemEntriesText);

            var reopened = new UninstallerViewModel(
                new FakeBackend(Listing("A"), Listing("Drv", kind: UninstallEntryKind.Driver)), logging, new SettingsService(logging, path));
            await reopened.LoadAsync();

            Assert.True(reopened.ShowSystemEntries);
            Assert.True(SectionOf(reopened, UninstallSection.Drivers).IsVisible);

            reopened.ShowSystemEntries = false;
            Assert.False(SectionOf(reopened, UninstallSection.Drivers).IsVisible);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_search_that_matches_only_hidden_system_rows_offers_them_without_showing_them()
    {
        var (vm, _) = await LoadedAsync(Listing("Browser"), Listing("Intel Wifi", kind: UninstallEntryKind.Driver));

        vm.SearchText = "intel";

        Assert.True(vm.ShowsEmptyText);
        Assert.False(vm.ShowSystemEntries);
        Assert.Empty(SectionOf(vm, UninstallSection.Drivers).Rows);
        var offered = Assert.Single(vm.OtherMatches);
        Assert.Equal(UninstallSection.Drivers, offered.Kind);
        Assert.Equal("1 in Drivers (hidden)", offered.OtherMatchText);

        vm.ShowSectionCommand.Execute(offered);

        Assert.True(vm.ShowSystemEntries);
        Assert.Same(offered, vm.ActiveSection);
        Assert.Equal(["Intel Wifi"], vm.ActiveSection.Rows.Select(row => row.Name));
    }

    [Fact]
    public async Task A_ticked_driver_row_keeps_its_tab_visible()
    {
        var (vm, _) = await LoadedAsync(Listing("A"), Listing("Drv", kind: UninstallEntryKind.Driver), Listing("Other", kind: UninstallEntryKind.Driver));
        vm.ShowSystemEntries = true;
        Row(vm, "Drv").IsSelected = true;

        vm.ShowSystemEntries = false;

        var drivers = SectionOf(vm, UninstallSection.Drivers);
        Assert.True(drivers.IsVisible);
        Assert.Equal(["Drv"], drivers.Rows.Select(row => row.Name));
        Assert.Equal(1, vm.SelectedCount);

        Row(vm, "Drv").IsSelected = false;
        vm.ShowSystemEntries = true;
        vm.ShowSystemEntries = false;

        Assert.False(drivers.IsVisible);
    }
}
