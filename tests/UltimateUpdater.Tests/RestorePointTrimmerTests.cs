using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The older-restore-points row: only the newest point stays, each removal goes through the restore API by its own number, and nothing else on the volume is touched.</summary>
public class RestorePointTrimmerTests
{
    private sealed class FakeStore : IRestorePointStore
    {
        public List<RestorePointInfo> Points { get; } = [];
        public HashSet<int> Refused { get; } = [];
        public List<int> Removed { get; } = [];
        public long Used { get; set; } = 3000;
        public long PerPoint { get; set; } = 1000;
        public bool ListThrows { get; set; }

        public IReadOnlyList<RestorePointInfo> List() =>
            ListThrows ? throw new InvalidOperationException("no access") : [.. Points];

        public bool Remove(int sequenceNumber)
        {
            if (Refused.Contains(sequenceNumber))
                return false;

            Removed.Add(sequenceNumber);
            Points.RemoveAll(p => p.SequenceNumber == sequenceNumber);
            Used -= PerPoint;
            return true;
        }

        public long? UsedBytes() => Used;
    }

    private static RestorePointInfo Point(int sequence, int daysAgo) =>
        new(sequence, new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero).AddDays(-daysAgo), "point " + sequence);

    private static FakeStore StoreWith(params RestorePointInfo[] points)
    {
        var store = new FakeStore();
        store.Points.AddRange(points);
        return store;
    }

    private static RestorePointTrimmer Trimmer(FakeStore store) => new(store, new LoggingService());

    [Fact]
    public void Keeps_exactly_the_newest()
    {
        // Listed out of order on purpose: the newest is chosen by creation time, not by list position.
        var store = StoreWith(Point(7, 2), Point(9, 0), Point(5, 9), Point(8, 1));

        var outcome = Trimmer(store).Trim(null, CancellationToken.None);

        Assert.Equal([5, 7, 8], store.Removed);
        Assert.Equal(9, Assert.Single(store.Points).SequenceNumber);
        Assert.Equal(3, outcome.DeletedFiles);
        Assert.Equal(0, outcome.SkippedFiles);
        Assert.False(outcome.Failed);
    }

    [Fact]
    public void A_single_restore_point_is_nothing_found_and_nothing_removed()
    {
        var store = StoreWith(Point(1, 0));

        var (count, bytes) = Trimmer(store).Measure();
        var outcome = Trimmer(store).Trim(null, CancellationToken.None);

        Assert.Equal((0, 0L), (count, bytes));
        Assert.Empty(store.Removed);
        Assert.Equal(0, outcome.DeletedFiles);
        Assert.False(outcome.Failed);
    }

    [Fact]
    public void The_same_creation_time_keeps_the_higher_sequence_number()
    {
        var store = StoreWith(Point(4, 0), Point(6, 0), Point(5, 0));

        Trimmer(store).Trim(null, CancellationToken.None);

        Assert.Equal(6, Assert.Single(store.Points).SequenceNumber);
    }

    [Fact]
    public void The_size_is_the_used_space_shared_out_by_count()
    {
        var store = StoreWith(Point(1, 3), Point(2, 2), Point(3, 1), Point(4, 0));
        store.Used = 4000;

        var (count, bytes) = Trimmer(store).Measure();

        Assert.Equal(3, count);
        Assert.Equal(3000, bytes);
    }

    [Fact]
    public void Freed_is_the_used_space_before_minus_after_and_a_refused_point_is_skipped()
    {
        var store = StoreWith(Point(1, 3), Point(2, 2), Point(3, 1), Point(4, 0));
        store.Used = 4000;
        store.Refused.Add(2);

        var outcome = Trimmer(store).Trim(null, CancellationToken.None);

        Assert.Equal(2000, outcome.FreedBytes);
        Assert.Equal(2, outcome.DeletedFiles);
        Assert.Equal(1, outcome.SkippedFiles);
        Assert.Contains(store.Points, p => p.SequenceNumber == 2);
    }

    [Fact]
    public void A_list_that_cannot_be_read_fails_and_removes_nothing()
    {
        var store = StoreWith(Point(1, 1), Point(2, 0));
        store.ListThrows = true;

        var outcome = Trimmer(store).Trim(null, CancellationToken.None);

        Assert.True(outcome.Failed);
        Assert.Empty(store.Removed);
        Assert.Equal((0, 0L), Trimmer(store).Measure());
    }

    [Fact]
    public void A_stop_between_two_removals_keeps_the_rest()
    {
        var store = StoreWith(Point(1, 3), Point(2, 2), Point(3, 1), Point(4, 0));
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(_ => cts.Cancel());

        var outcome = Trimmer(store).Trim(progress, cts.Token);

        Assert.True(outcome.WasStopped);
        Assert.Equal(1, outcome.DeletedFiles);
        Assert.Equal(3, store.Points.Count);
    }

    private sealed class SyncProgress(Action<CleanupProgress> onReport) : IProgress<CleanupProgress>
    {
        public void Report(CleanupProgress value) => onReport(value);
    }

    [Fact]
    public async Task The_service_trims_only_in_an_elevated_process()
    {
        var target = CleanupCatalog.Build().Single(t => t.Kind == CleanupKind.RestorePoints);
        var store = StoreWith(Point(1, 1), Point(2, 0));
        var service = new CleanupService(new LoggingService()) { RestorePointStore = store };

        try
        {
            ElevationService.IsElevatedForTest.Value = false;
            var refused = await service.CleanAsync(target, null, CancellationToken.None);
            var scanRefused = await service.ScanAsync(target, CancellationToken.None);
            Assert.True(refused.NeedsAdmin);
            Assert.Empty(store.Removed);
            Assert.Equal(0, scanRefused.Files);

            ElevationService.IsElevatedForTest.Value = true;
            var scan = await service.ScanAsync(target, CancellationToken.None);
            var done = await service.CleanAsync(target, null, CancellationToken.None);
            Assert.Equal(1, scan.Files);
            Assert.Equal(1, done.DeletedFiles);
            Assert.Equal([1], store.Removed);
        }
        finally
        {
            ElevationService.IsElevatedForTest.Value = null;
        }
    }

    [Fact]
    public void The_row_is_off_by_default_elevated_and_in_the_windows_maintenance_group()
    {
        var target = CleanupCatalog.Build().Single(t => t.Id == "old-restore-points");

        Assert.False(target.DefaultEnabled);
        Assert.True(target.NeedsElevation);
        Assert.Equal(CleanupRiskLevel.Considered, target.RiskLevel);
        Assert.Equal(CleanupGroupKey.WindowsMaintenance, CleanupGroups.For(target));
        Assert.False(CleanupHeadlessRules.AllowsUnattended(target));
        Assert.True(CleanupService.SkipsWithoutAdmin(target, processElevated: false));
        Assert.Equal("cleanup-repair", CleanupViewModel.ElevatedJobKindFor(CleanupKind.RestorePoints));
    }

    [Fact]
    public void Never_calls_vssadmin_or_shadow_copy_delete()
    {
        var folder = Path.Combine(RepoRoot(), "src", "UltimateUpdater", "Services", "Cleanup");
        var offenders = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Select(path => (path, text: File.ReadAllText(path)))
            .Where(f => f.text.Contains("vssadmin", StringComparison.OrdinalIgnoreCase)
                        || f.text.Contains("Win32_ShadowCopy", StringComparison.OrdinalIgnoreCase)
                        || f.text.Contains("shadowcopy", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetFileName(f.path))
            .ToList();

        Assert.True(offenders.Count == 0, "the cleanup must not name the shadow copy tool or classes: " + string.Join(", ", offenders));

        // The deny list that keeps the tool out of every child launch stays as it was.
        var denyList = File.ReadAllText(Path.Combine(RepoRoot(), "src", "UltimateUpdater", "Services", "Security", "CommandDenyList.cs"));
        Assert.Contains("\"vssadmin\"", denyList);
    }

    [Fact]
    public void Waits_for_the_runs_own_restore_point()
    {
        // The row sits in the lane that awaits the run's restore point task, so that point exists and is the newest one kept.
        Assert.Equal(CleanupViewModel.CleanupLane.Registry, CleanupViewModel.LaneFor(CleanupKind.RestorePoints));

        var run = File.ReadAllText(Path.Combine(RepoRoot(), "src", "UltimateUpdater", "ViewModels", "Cleanup", "CleanupViewModel.Run.cs"));
        Assert.Contains("RunLaneInOrderAsync(registryLane, elevatedTargets, _cleanCts.Token, restorePointTask)", run);
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UltimateUpdater.slnx")))
            directory = directory.Parent;

        Assert.True(directory is not null, "the repository root is not above the test binaries any more");
        return directory!.FullName;
    }
}
