using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

public partial class UninstallerViewModelTests
{
    [Fact]
    public void The_filter_is_saved_and_read_back()
    {
        var directory = Directory.CreateTempSubdirectory("uninstaller-filter-");
        try
        {
            var path = Path.Combine(directory.FullName, "settings.json");
            var logging = new LoggingService();
            var settings = new SettingsService(logging, path);
            var vm = new UninstallerViewModel(new FakeBackend(), logging, settings);

            vm.ApplyFilter(new UninstallFilter
            {
                Risks = new HashSet<CleanupRiskLevel> { CleanupRiskLevel.Safe, CleanupRiskLevel.Considered },
                Kinds = new HashSet<UninstallEntryKind> { UninstallEntryKind.StoreApp },
                InstalledLast30Days = true,
                MinSizeMegabytes = 500,
                SuggestedOnly = true,
                ShowSystemEntries = true,
            });
            settings.Flush();

            var reopened = new UninstallerViewModel(new FakeBackend(), logging, new SettingsService(logging, path));
            Assert.True(reopened.Filter.Risks.SetEquals([CleanupRiskLevel.Safe, CleanupRiskLevel.Considered]));
            Assert.True(reopened.Filter.Kinds.SetEquals([UninstallEntryKind.StoreApp]));
            Assert.True(reopened.Filter.InstalledLast30Days);
            Assert.Equal(500L, reopened.Filter.MinSizeMegabytes);
            Assert.False(reopened.Filter.SuggestedOnly);
            Assert.True(reopened.Filter.ShowSystemEntries);
            Assert.Equal(5, reopened.FilterActiveCount);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Clear_filters_restores_the_default_visibility_switches()
    {
        var vm = new UninstallerViewModel(new FakeBackend(), new LoggingService());
        Assert.False(vm.ClearFilterCommand.CanExecute(null));

        vm.HideUnavailable = false;
        vm.HideGames = true;
        Assert.Equal(2, vm.FilterActiveCount);
        Assert.True(vm.ClearFilterCommand.CanExecute(null));

        vm.ClearFilterCommand.Execute(null);

        Assert.True(vm.HideUnavailable);
        Assert.False(vm.HideGames);
        Assert.Equal(0, vm.FilterActiveCount);
        Assert.False(vm.ClearFilterCommand.CanExecute(null));
    }

    [Fact]
    public void Clearing_filters_brings_back_rows_hidden_by_the_filter_without_clearing_search()
    {
        var vm = new UninstallerViewModel(new FakeBackend(), new LoggingService());
        vm.SetListings([Listing("Matching app"), Listing("Other app")]);
        vm.SearchText = "Matching";

        vm.ApplyFilter(new UninstallFilter { MinSizeMegabytes = 100 });

        Assert.True(vm.EmptyBecauseFiltered);
        Assert.True(vm.EmptyBecauseFilterCriteria);
        Assert.False(vm.EmptyBecauseUnavailable);
        Assert.Equal(vm.Loc["EmptyStateFiltered"], vm.EmptyText);

        vm.ClearFilterCommand.Execute(null);

        Assert.False(vm.EmptyBecauseFiltered);
        Assert.Equal(0, vm.FilterActiveCount);
        Assert.Equal("Matching", vm.SearchText);
        Assert.Equal("Matching app", Assert.Single(vm.ActiveSection.Rows).Name);
    }
}
