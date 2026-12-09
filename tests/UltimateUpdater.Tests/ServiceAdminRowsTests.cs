using System.Text.Json;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Which cleanup rows the SYSTEM service may know and run, and what building that set touches.</summary>
public class ServiceAdminRowsTests
{
    private const string RestorePoints = "old-restore-points";

    [Fact]
    public void Building_the_admin_row_set_never_resolves_the_app_data_folders()
    {
        var before = CleanupCatalog.OwnDataResolveCount;

        var rows = ServiceConfigStore.DefaultAdminRows();

        Assert.NotEmpty(rows);
        Assert.Equal(before, CleanupCatalog.OwnDataResolveCount);
    }

    [Fact]
    public void The_older_restore_points_need_admin_but_are_never_an_unattended_admin_row()
    {
        var catalog = CleanupCatalog.Build();
        Assert.Contains(catalog, target => target.Id == RestorePoints && target.NeedsElevation);

        var rows = CleanupHeadlessRules.UnattendedAdminRowIds(catalog);

        Assert.DoesNotContain(RestorePoints, rows);
        Assert.DoesNotContain(RestorePoints, ServiceConfigStore.DefaultAdminRows());
        Assert.All(rows, id => Assert.True(CleanupHeadlessRules.AllowsUnattended(catalog.First(target => target.Id == id))));
        Assert.Contains("windows-temp", rows);
    }

    [Fact]
    public void A_profile_that_ticks_the_older_restore_points_never_puts_them_in_the_config()
    {
        var rows = CleanupHeadlessRules.UnattendedAdminRowIds(CleanupCatalog.Build());
        var automation = new AutomationSettings
        {
            BackgroundTasks = true,
            CleanupPlans =
            [
                new CleanupPlan { Id = "aaaa", ProfileId = "p", Mode = AutomationMode.Automatic, Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } },
            ],
        };

        var config = ServiceConfigBuilder.Build(
            automation, false, _ => new HashSet<string> { RestorePoints, "windows-temp" }, rows);

        Assert.DoesNotContain(RestorePoints, config.AdminScope.CleanupRowIds);
        Assert.Contains("windows-temp", config.AdminScope.CleanupRowIds);
    }

    [Fact]
    public void A_config_listing_the_older_restore_points_is_refused()
    {
        var rows = CleanupHeadlessRules.UnattendedAdminRowIds(CleanupCatalog.Build());
        var config = new ServiceConfig { AdminScope = new ServiceAdminScope { CleanupRowIds = [RestorePoints] } };

        Assert.False(ServiceConfigValidator.TryValidate(config, () => rows, out var error));
        Assert.Contains("unattended admin row", error);
    }

    [Fact]
    public void A_worker_started_by_the_service_refuses_the_older_restore_points_even_when_the_scope_lists_them()
    {
        var scope = new ServiceAdminScope { CleanupRowIds = [RestorePoints, "windows-temp"] };
        using var payload = JsonDocument.Parse("""{"command":"clean","targetIds":["old-restore-points"]}""");

        // The catalogue's own rules decide (no seam): the row is refused, so no run without a consent prompt reaches it.
        Assert.False(ViaServiceGate.Allows("cleanup", payload.RootElement.Clone(), scope, out var reason));
        Assert.False(string.IsNullOrEmpty(reason));

        using var temp = JsonDocument.Parse("""{"command":"clean","targetIds":["windows-temp"]}""");
        Assert.True(ViaServiceGate.Allows("cleanup", temp.RootElement.Clone(), scope, out _));
    }
}
