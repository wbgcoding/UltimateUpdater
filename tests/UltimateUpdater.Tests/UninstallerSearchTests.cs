using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

[Collection("UiLanguage")]
public class UninstallerSearchTests
{
    [Fact]
    public async Task Search_finds_a_program_by_a_part_of_its_install_folder()
    {
        var listing = UninstallerViewModelTests.Listing("Alpha");
        listing = listing with { Entry = listing.Entry with { InstallLocation = @"D:\Games\Example" } };
        var (vm, _) = await UninstallerViewModelTests.LoadedAsync(listing);

        vm.SearchText = "  gAmEs  ";

        Assert.Equal("Alpha", Assert.Single(vm.Sections[0].Rows).Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_finds_a_program_by_a_part_of_its_uninstall_command(bool quiet)
    {
        var listing = UninstallerViewModelTests.Listing("Alpha");
        var entry = quiet
            ? listing.Entry with { QuietUninstallString = @"C:\Tools\SpecialSetup.exe /quiet" }
            : listing.Entry with { UninstallString = @"C:\Tools\SpecialSetup.exe /remove" };
        var (vm, _) = await UninstallerViewModelTests.LoadedAsync(listing with { Entry = entry });

        vm.SearchText = "specialsetup";

        Assert.Equal("Alpha", Assert.Single(vm.Sections[0].Rows).Name);
    }

    [Theory]
    [InlineData("q")]
    [InlineData("z")]
    [InlineData("x")]
    public async Task A_one_letter_query_does_not_search_folders_and_commands(string query)
    {
        var listing = UninstallerViewModelTests.Listing("Alpha", publisher: "Acme");
        listing = listing with { Entry = listing.Entry with { InstallLocation = @"C:\q", QuietUninstallString = "z", UninstallString = "x" } };
        var (vm, _) = await UninstallerViewModelTests.LoadedAsync(listing);

        vm.SearchText = query;

        Assert.Empty(vm.Sections[0].Rows);
        vm.SearchText = "a";
        Assert.Single(vm.Sections[0].Rows);
    }

    [Fact]
    public async Task A_store_app_without_folder_or_command_still_matches_by_name()
    {
        var (vm, _) = await UninstallerViewModelTests.LoadedAsync(
            UninstallerViewModelTests.Listing("StoreExample", kind: UninstallEntryKind.StoreApp));

        vm.SearchText = "store";

        Assert.Equal("StoreExample", Assert.Single(vm.Sections[0].Rows).Name);
    }
}
