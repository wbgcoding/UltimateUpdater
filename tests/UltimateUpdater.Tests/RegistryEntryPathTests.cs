using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A registry finding is always a whole key, so its detail-list row path is its key path and an
/// exclusion by that path covers exactly that finding.</summary>
public class RegistryEntryPathTests
{
    private const string UninstallRoot = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    [Fact]
    public void A_key_finding_keeps_its_key_path_as_the_row_path()
    {
        const string key = UninstallRoot + @"\gone";
        var finding = new RegistryFinding(RegistryCleanupCategory.UninstallEntries, key, null, "gone", @"C:\gone.exe");

        Assert.Equal(key, CleanupService.RegistryEntryPath(finding));
    }

    [Fact]
    public void A_row_path_exclusion_covers_only_that_entry()
    {
        var first = new RegistryFinding(RegistryCleanupCategory.UninstallEntries, UninstallRoot + @"\a", null, "a", @"C:\gone\a.exe");
        var second = new RegistryFinding(RegistryCleanupCategory.UninstallEntries, UninstallRoot + @"\b", null, "b", @"C:\gone\b.exe");
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { CleanupService.RegistryEntryPath(first) };

        Assert.True(CleanupService.IsRegistryFindingExcluded(first, excluded));
        Assert.False(CleanupService.IsRegistryFindingExcluded(second, excluded));
    }
}
