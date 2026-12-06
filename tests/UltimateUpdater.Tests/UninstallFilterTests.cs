using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

public class UninstallFilterTests
{
    private static readonly DateOnly Today = new(2026, 1, 31);
    private readonly HashSet<string> _suggested = new(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void A_row_passes_when_no_filter_is_set()
    {
        var filter = new UninstallFilter();

        Assert.False(filter.IsActive);
        Assert.Equal(0, filter.ActiveCount);
        Assert.True(filter.Passes(new(Listing("App")), Today, _suggested));
    }

    [Fact]
    public void Risk_filter_keeps_only_the_chosen_levels()
    {
        var filter = new UninstallFilter { Risks = new HashSet<CleanupRiskLevel> { CleanupRiskLevel.Safe, CleanupRiskLevel.Considered } };

        Assert.Equal(1, filter.ActiveCount);
        Assert.True(filter.Passes(new(Listing("Safe")), Today, _suggested));
        Assert.True(filter.Passes(new(Listing("Considered", CleanupRiskLevel.Considered)), Today, _suggested));
        Assert.False(filter.Passes(new(Listing("Risky", CleanupRiskLevel.Risky)), Today, _suggested));
    }

    [Fact]
    public void Kind_filter_keeps_only_the_chosen_kinds()
    {
        var filter = new UninstallFilter { Kinds = new HashSet<UninstallEntryKind> { UninstallEntryKind.StoreApp } };

        Assert.True(filter.Passes(new(Listing("Store app", kind: UninstallEntryKind.StoreApp)), Today, _suggested));
        Assert.False(filter.Passes(new(Listing("Classic app")), Today, _suggested));
    }

    [Fact]
    public void Last_30_days_filter_drops_rows_without_a_date()
    {
        var filter = new UninstallFilter { InstalledLast30Days = true };

        Assert.False(filter.Passes(new(Listing("Unknown")), Today, _suggested));
        Assert.False(filter.Passes(new(Listing("Older", installed: Today.AddDays(-31))), Today, _suggested));
        Assert.True(filter.Passes(new(Listing("At cutoff", installed: Today.AddDays(-30))), Today, _suggested));
    }

    [Fact]
    public void Size_filter_drops_rows_without_a_size()
    {
        const long minimum = 100L * 1024 * 1024;
        var filter = new UninstallFilter { MinSizeMegabytes = 100 };

        Assert.False(filter.Passes(new(Listing("Unknown")), Today, _suggested));
        Assert.False(filter.Passes(new(Listing("Below cutoff", size: minimum-1)), Today, _suggested));
        Assert.True(filter.Passes(new(Listing("At cutoff", size: minimum)), Today, _suggested));
    }

    [Fact]
    public void Suggested_only_uses_the_supplied_keys_and_the_system_switch_does_not_filter_rows()
    {
        var listing = Listing("Suggested");
        _suggested.Add(listing.Entry.Key);
        var filter = new UninstallFilter { SuggestedOnly = true, ShowSystemEntries = true };

        Assert.True(filter.IsActive);
        Assert.Equal(2, filter.ActiveCount);
        Assert.True(filter.Passes(new(listing), Today, _suggested));
        Assert.False(filter.Passes(new(Listing("Other")), Today, _suggested));
        Assert.True((filter with { SuggestedOnly = false }).Passes(new(Listing("Other")), Today, _suggested));
    }

    [Fact]
    public void A_ticked_row_is_never_filtered_out()
    {
        var vm = new UninstallerViewModel(new FakeBackend(), new LoggingService());
        vm.SetListings([Listing("Ticked"), Listing("Unticked"), Listing("Running")]);
        var ticked = vm.AllRows[0];
        var running = vm.AllRows[2];
        ticked.IsSelected = true;
        running.State = UninstallRowState.Running;

        vm.ApplyFilter(new UninstallFilter { MinSizeMegabytes = 100 });

        Assert.Contains(ticked, vm.ActiveSection.Rows);
        Assert.Contains(running, vm.ActiveSection.Rows);
        Assert.DoesNotContain(vm.AllRows[1], vm.ActiveSection.Rows);

        ticked.IsSelected = false;

        Assert.Same(running, Assert.Single(vm.ActiveSection.Rows));
    }
}
