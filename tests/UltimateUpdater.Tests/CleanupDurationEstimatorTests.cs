using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public class CleanupDurationEstimatorTests
{
    private static CleanupTarget Target(string id, CleanupKind kind, DriveMediaType media = DriveMediaType.Unknown) =>
        new(id, "x", "y", kind, DefaultEnabled: false, CleanupRiskLevel.Safe, "x") { MediaType = media };

    private static CleanupHistoryEntry Run(string id, long? ms, bool notDone = false) => new()
    {
        Timestamp = DateTimeOffset.Now,
        Areas = [new CleanupHistoryArea { Id = id, TitleKey = "x", DurationMs = ms, NotDone = notDone }],
    };

    [Fact]
    public void The_median_of_the_last_five_runs_is_used()
    {
        // Newest first: five recent runs (10, 20, 30, 40, 50 s) and an old outlier that is out of the window.
        long[] seconds = [50, 10, 40, 20, 30, 9999];
        var history = seconds.Select(s => Run("temp", s * 1000)).ToList();

        var estimator = new CleanupDurationEstimator(history);

        Assert.Equal(TimeSpan.FromSeconds(30), estimator.Recorded("temp"));
        Assert.Equal(TimeSpan.FromSeconds(30), estimator.Estimate(Target("temp", CleanupKind.Directories)));
    }

    [Fact]
    public void An_even_count_averages_the_two_middle_values()
    {
        var estimator = new CleanupDurationEstimator([Run("a", 10_000), Run("a", 20_000)]);

        Assert.Equal(TimeSpan.FromSeconds(15), estimator.Recorded("a"));
    }

    [Fact]
    public void An_area_that_was_not_done_or_has_no_duration_does_not_count()
    {
        var estimator = new CleanupDurationEstimator(
            [Run("a", 5_000, notDone: true), Run("a", null), Run("a", 0), Run("a", 8_000)]);

        Assert.Equal(TimeSpan.FromSeconds(8), estimator.Recorded("a"));
        Assert.Null(estimator.Recorded("never-run"));
    }

    [Theory]
    [InlineData("temp", CleanupKind.Directories, DriveMediaType.Unknown, 10)]
    [InlineData("bin", CleanupKind.RecycleBin, DriveMediaType.Unknown, 5)]
    [InlineData("dc", CleanupKind.DiskCleanup, DriveMediaType.Unknown, 180)]
    [InlineData("system-repair-dism", CleanupKind.SystemRepair, DriveMediaType.Unknown, 1200)]
    [InlineData("system-repair-sfc", CleanupKind.SystemRepair, DriveMediaType.Unknown, 900)]
    [InlineData("component-cleanup", CleanupKind.SystemRepair, DriveMediaType.Unknown, 600)]
    [InlineData("defrag-c", CleanupKind.Defragmentation, DriveMediaType.Ssd, 60)]
    [InlineData("defrag-d", CleanupKind.Defragmentation, DriveMediaType.Hdd, 3600)]
    [InlineData("browser", CleanupKind.BrowserData, DriveMediaType.Unknown, 30)]
    public void Without_a_record_the_guess_of_the_kind_applies(string id, CleanupKind kind, DriveMediaType media, int seconds)
    {
        var estimator = new CleanupDurationEstimator([]);

        Assert.Equal(TimeSpan.FromSeconds(seconds), estimator.Estimate(Target(id, kind, media)));
    }

    [Fact]
    public void Parallel_lanes_take_the_maximum_and_the_steps_of_one_lane_add_up()
    {
        var estimator = new CleanupDurationEstimator([]);
        CleanupTarget[] selection =
        [
            Target("system-repair-dism", CleanupKind.SystemRepair),
            Target("system-repair-sfc", CleanupKind.SystemRepair),
            Target("temp", CleanupKind.Directories),
            Target("dc", CleanupKind.DiskCleanup),
        ];

        // Repair lane 20 + 15 min, file lane 10 s, Disk Cleanup lane 3 min: the repair lane decides.
        var estimate = estimator.Estimate(selection, t => t.Kind == CleanupKind.SystemRepair ? "repair" : t.Kind.ToString());

        Assert.Equal(TimeSpan.FromMinutes(35), estimate);
    }

    [Fact]
    public void Nothing_selected_takes_no_time()
    {
        Assert.Equal(TimeSpan.Zero, new CleanupDurationEstimator([]).Estimate([], t => t.Kind));
    }
}
