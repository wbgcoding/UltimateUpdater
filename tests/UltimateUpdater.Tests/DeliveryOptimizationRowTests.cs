using UltimateUpdater.Services.Cleanup;
using Xunit;

namespace UltimateUpdater.Tests;

/// <summary>
/// The old Delivery Optimization row listed a folder current Windows no longer uses, so it always read
/// "nothing found" while the real cache (owned by the running service) stayed. The row is gone; Disk
/// Cleanup's own Delivery Optimization handler covers the real cache and its row says so.
/// </summary>
public class DeliveryOptimizationRowTests
{
    [Fact]
    public void No_catalog_row_lists_a_delivery_optimization_folder()
    {
        var targets = CleanupCatalog.Build();

        Assert.DoesNotContain(targets, t => t.Id == "delivery-optimization");
        Assert.DoesNotContain(targets, t => t.Directories.Any(d =>
            d.Contains("DeliveryOptimization", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void The_disk_cleanup_row_lists_the_delivery_optimization_files_as_a_measured_part()
    {
        LocalizationService.Instance.Apply("en");

        var part = Assert.Single(CleanupService.DiskCleanupParts, p => p.Handler == "Delivery Optimization Files");
        Assert.Contains("Delivery Optimization", LocalizationService.Instance[part.NameKey], StringComparison.Ordinal);
        Assert.Contains(part.Handler, CleanupService.SafeVolumeCaches);
    }
}
