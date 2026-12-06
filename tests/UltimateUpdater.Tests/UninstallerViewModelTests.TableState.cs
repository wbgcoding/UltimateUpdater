using UltimateUpdater.Models.Settings;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

public partial class UninstallerViewModelTests
{
    [Fact]
    public void The_chosen_sort_is_saved_and_read_back()
    {
        var directory = Directory.CreateTempSubdirectory("uninstaller-sort-");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var logging = new LoggingService();
            var settings = new SettingsService(logging, path);
            var vm = new UninstallerViewModel(new FakeBackend(), logging, settings);

            vm.SortByCommand.Execute("size");
            settings.Flush();

            var reopened = new UninstallerViewModel(new FakeBackend(), logging, new SettingsService(logging, path));
            reopened.SetListings([Listing("Alpha", size: 1024), Listing("Beta", size: 2048)]);

            Assert.Equal("size", reopened.SortColumn);
            Assert.True(reopened.SortDescending);
            Assert.Equal(["Beta", "Alpha"], reopened.Sections[0].Rows.Select(row => row.Name));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_saved_sort_column_that_no_longer_exists_falls_back_to_the_default()
    {
        var directory = Directory.CreateTempSubdirectory("uninstaller-sort-");
        try
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(directory.FullName, "settings.json"));
            settings.Current.Ui.Tables["uninstaller"] = new TableLayoutState
            {
                SortColumn = "obsolete",
                SortDescending = true,
            };

            var vm = new UninstallerViewModel(new FakeBackend(), logging, settings);

            Assert.Equal("name", vm.SortColumn);
            Assert.False(vm.SortDescending);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
