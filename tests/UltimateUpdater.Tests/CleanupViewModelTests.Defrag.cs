using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private static CleanupViewModel CreateWithDefragRow(DateTime? optimizedAt, DateTime now)
    {
        var previous = DriveOptimizationHistory.Reader;
        DriveOptimizationHistory.Reader = _ => optimizedAt;
        try
        {
            var target = Assert.Single(CleanupCatalog.BuildDriveDefragTargets(
                [new CleanupCatalog.DriveFacts("C:", "System", DriveType.Fixed, 500_000_000_000, DriveMediaType.Hdd, IsUsb: false)]));
            var logging = new LoggingService();
            var viewModel = new CleanupViewModel(
                new CleanupService(logging), logging, CreateSettings(), catalogBuilder: _ => [target])
            {
                Clock = () => now,
            };
            WpfHarness.WaitForCleanupCatalog(viewModel);
            return viewModel;
        }
        finally
        {
            DriveOptimizationHistory.Reader = previous;
        }
    }

    [Fact]
    public void Not_needed_after_a_run_within_seven_days()
    {
        var now = new DateTime(2026, 6, 10, 12, 0, 0);
        var row = Assert.Single(CreateWithDefragRow(now.AddDays(-3), now).Items);

        Assert.True(row.ShowsDefragLine);
        Assert.True(row.ShowsDefragNotNeeded);
        Assert.Equal(LocalizationService.Instance["CleanupDefragNotNeeded"], row.DefragNotNeededText);
        Assert.Equal(
            string.Format(LocalizationService.Instance["CleanupDefragLastRun"],
                string.Format(LocalizationService.Instance["CleanupDaysAgo"], 3)),
            row.DefragLastRunText);

        // Still tickable: nothing unticks the row or blocks it.
        row.IsSelected = true;
        Assert.True(row.IsSelected);
    }

    [Fact]
    public void An_older_run_shows_its_age_but_not_the_not_needed_state()
    {
        var now = new DateTime(2026, 6, 10, 12, 0, 0);
        var row = Assert.Single(CreateWithDefragRow(now.AddDays(-30), now).Items);

        Assert.True(row.ShowsDefragLine);
        Assert.False(row.ShowsDefragNotNeeded);
        Assert.Contains("30", row.DefragLastRunText);
    }

    [Fact]
    public void A_run_today_reads_today_and_yesterday_reads_yesterday()
    {
        var now = new DateTime(2026, 6, 10, 12, 0, 0);
        var loc = LocalizationService.Instance;

        var today = Assert.Single(CreateWithDefragRow(now.AddHours(-2), now).Items);
        Assert.Equal(string.Format(loc["CleanupDefragLastRun"], loc["CleanupToday"]), today.DefragLastRunText);

        var yesterday = Assert.Single(CreateWithDefragRow(now.AddDays(-1).AddHours(-5), now).Items);
        Assert.Equal(string.Format(loc["CleanupDefragLastRun"], loc["CleanupYesterday"]), yesterday.DefragLastRunText);
    }

    [Fact]
    public void A_drive_without_a_record_says_so_and_is_not_marked_not_needed()
    {
        var row = Assert.Single(CreateWithDefragRow(null, new DateTime(2026, 6, 10)).Items);

        Assert.True(row.ShowsDefragLine);
        Assert.False(row.ShowsDefragNotNeeded);
        Assert.Equal(LocalizationService.Instance["CleanupDefragNeverRun"], row.DefragLastRunText);
    }

    [Fact]
    public void Other_rows_show_no_optimisation_line()
    {
        var viewModel = CreateWithTargets(RepairTarget("system-repair-sfc"));
        var row = Assert.Single(viewModel.Items);

        Assert.False(row.ShowsDefragLine);
        Assert.False(row.ShowsDefragNotNeeded);
        Assert.Equal(string.Empty, row.DefragLastRunText);
    }
}
