using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The registry catalogue has one row: orphaned uninstall entries. Pure and structural, no registry
/// access: <see cref="CleanupServiceTests"/> covers the real scan and clean.
/// </summary>
public class RegistryCleanupCatalogTests
{
    [Fact]
    public void Only_the_uninstall_entries_row_remains()
    {
        var targets = RegistryCleanupCatalog.Build();

        var target = Assert.Single(targets);
        Assert.Equal("registry-orphaned-uninstall", target.Id);
        Assert.Equal(CleanupKind.RegistryCleanup, target.Kind);
        Assert.True(target.NeedsElevation);
        Assert.False(target.DefaultEnabled);
        Assert.Equal(CleanupRiskLevel.Risky, target.RiskLevel);
        Assert.Equal([RegistryCleanupCategory.UninstallEntries], target.RegistryCategories);
    }

    [Fact]
    public void The_removed_reference_row_is_gone_from_the_whole_catalogue()
    {
        Assert.DoesNotContain(CleanupCatalog.Build(), t => t.Id == "registry-orphaned-references");
    }

    /// <summary>Every category is reachable from exactly one row, none dropped, none duplicated.</summary>
    [Fact]
    public void Every_category_belongs_to_exactly_one_row()
    {
        var allCategories = RegistryCleanupCatalog.Build().SelectMany(t => t.RegistryCategories).ToList();

        Assert.Equal(Enum.GetValues<RegistryCleanupCategory>().Length, allCategories.Count);
        Assert.Equal(allCategories.Count, allCategories.Distinct().Count());
        foreach (var category in Enum.GetValues<RegistryCleanupCategory>())
            Assert.Contains(category, allCategories);
    }

    /// <summary>A number that belonged to a removed category (an older elevated worker's finding) has no
    /// roots, so nothing can be judged to lie under them.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_number_of_a_removed_category_has_no_roots(int removedNumber)
    {
        var removed = (RegistryCleanupCategory)removedNumber;

        Assert.False(Enum.IsDefined(removed));
        Assert.Empty(RegistryCleanupScanner.RootKeys(removed));
        Assert.False(RegistryCleanupScanner.IsUnderRoots(
            removed, @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\x", null));
    }

    /// <summary>History files written while the merged registry row existed still name its title key.</summary>
    [Fact]
    public void Old_history_titles_of_the_removed_registry_row_stay_translated()
    {
        Assert.Contains("CleanupRegistryOrphans", CleanupHistoryService.CleanupHistoryLegacyTitles);
        Assert.False(string.IsNullOrWhiteSpace(
            LocalizationService.Instance["CleanupRegistryOrphans"]));
    }
}
