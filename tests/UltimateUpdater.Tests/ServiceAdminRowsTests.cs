using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Which cleanup rows the SYSTEM service may know and run, and what building that set touches.</summary>
public class ServiceAdminRowsTests
{
    [Fact]
    public void Building_the_admin_row_set_never_resolves_the_app_data_folders()
    {
        var before = CleanupCatalog.OwnDataResolveCount;

        var rows = ServiceConfigStore.DefaultAdminRows();

        Assert.NotEmpty(rows);
        Assert.Equal(before, CleanupCatalog.OwnDataResolveCount);
    }
}
