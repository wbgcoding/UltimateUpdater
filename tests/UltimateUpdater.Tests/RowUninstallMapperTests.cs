using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>Which installed entry a row of the update table may be removed through.</summary>
public class RowUninstallMapperTests
{
    private static readonly UpdateItem OwnRow = new()
    {
        Id = "github:acme/fancytool",
        SourceId = "github-release",
        Category = UpdateCategory.Software,
        Name = "Fancy Tool",
        InstalledVersion = "1.0",
        AvailableVersion = "1.1",
    };

    private static UninstallListing Listing(UninstallMethod method) =>
        new(
            new InstalledProgramEntry { Key = @"HKLM\Uninstall\x", Kind = UninstallEntryKind.Program, Name = "Fancy Tool" },
            new UninstallPlan { Method = method, Executable = @"C:\Program Files\Ultimate Updater\unins000.exe" },
            new UninstallRisk(CleanupRiskLevel.Considered, UninstallRiskReason.Own, true));

    [Fact]
    public void A_self_uninstall_entry_is_never_offered_from_the_update_table_whatever_its_name()
    {
        Assert.Null(RowUninstallMapper.Match(OwnRow, null, [Listing(UninstallMethod.SelfUninstall)]));
    }

    [Fact]
    public void The_same_row_still_maps_to_a_plain_program_entry()
    {
        Assert.NotNull(RowUninstallMapper.Match(OwnRow, null, [Listing(UninstallMethod.QuietString)]));
    }
}
