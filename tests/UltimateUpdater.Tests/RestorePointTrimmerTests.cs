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
        public bool RemoveThrows { get; set; }
        public bool UsedThrows { get; set; }
        public bool UsedUnreadable { get; set; }

        /// <summary>Shadow copies of the volume that are not restore points (a backup tool's, Previous Versions).</summary>
        public int ForeignShadowCopies { get; set; }

        public IReadOnlyList<RestorePointInfo> List() =>
            ListThrows ? throw new InvalidOperationException("no access") : [.. Points];

        public bool Remove(int sequenceNumber)
        {
            if (RemoveThrows)
                throw new System.Runtime.InteropServices.COMException("gone");

            if (Refused.Contains(sequenceNumber))
                return false;

            Removed.Add(sequenceNumber);
            Points.RemoveAll(p => p.SequenceNumber == sequenceNumber);
            Used -= PerPoint;
            return true;
        }

        public long? UsedBytes() => UsedThrows ? throw new FormatException("bad size") : UsedUnreadable ? null : Used;

        public int? ShadowCopyCount() => Points.Count + ForeignShadowCopies;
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
        // Listed out of order on purpose: the newest is chosen by sequence number, not by list position.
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

        var (count, bytes, unknown) = Trimmer(store).Measure();
        var outcome = Trimmer(store).Trim(null, CancellationToken.None);

        Assert.Equal((0, 0L, false), (count, bytes, unknown));
        Assert.Empty(store.Removed);
        Assert.Equal(0, outcome.DeletedFiles);
        Assert.False(outcome.Failed);
    }

    [Fact]
    public void A_clock_set_back_does_not_make_an_old_point_the_newest()
    {
        // Point 3 was made last but carries an older creation time (the clock moved back): it is still the newest one.
        var store = StoreWith(Point(1, 5), Point(2, 4), Point(3, 20));

        Trimmer(store).Trim(null, CancellationToken.None);

        Assert.Equal([1, 2], store.Removed);
        Assert.Equal(3, Assert.Single(store.Points).SequenceNumber);
    }

    [Fact]
    public void A_point_with_an_unreadable_time_refuses_the_whole_trim()
    {
        var store = StoreWith(Point(1, 3), new RestorePointInfo(2, RestorePointInfo.UnreadableTime, "no time"), Point(3, 0));

        var outcome = Trimmer(store).Trim(null, CancellationToken.None);

        Assert.True(outcome.Failed);
        Assert.Empty(store.Removed);
        Assert.Equal(3, store.Points.Count);
        Assert.Equal((0, 0L, false), Trimmer(store).Measure());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a date")]
    [InlineData("99999999999999.000000+000")]
    public void A_creation_time_that_does_not_parse_reads_as_unreadable_and_never_throws(string? text)
    {
        Assert.True(new RestorePointInfo(1, WindowsRestorePointStore.ParseTime(text), string.Empty).HasUnreadableTime);
    }

    [Fact]
    public void A_creation_time_that_parses_is_kept()
    {
        var parsed = WindowsRestorePointStore.ParseTime("20261208120000.000000+000");

        Assert.False(new RestorePointInfo(1, parsed, string.Empty).HasUnreadableTime);
        Assert.Equal(2026, parsed.Year);
    }

    [Fact]
    public void A_store_that_throws_never_escapes_the_trimmer()
    {
        var removing = StoreWith(Point(1, 2), Point(2, 1), Point(3, 0));
        removing.RemoveThrows = true;
        var outcome = Trimmer(removing).Trim(null, CancellationToken.None);
        Assert.True(outcome.Failed);
        Assert.Equal(3, removing.Points.Count);

        var measuring = StoreWith(Point(1, 1), Point(2, 0));
        measuring.UsedThrows = true;
        Assert.Equal((0, 0L, false), Trimmer(measuring).Measure());
        Assert.True(Trimmer(measuring).Trim(null, CancellationToken.None).Failed);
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

        var (count, bytes, unknown) = Trimmer(store).Measure();

        Assert.Equal(3, count);
        Assert.Equal(3000, bytes);
        Assert.False(unknown);
    }

    [Fact]
    public void Shadow_copies_of_other_makers_make_the_size_unknown()
    {
        var store = StoreWith(Point(1, 3), Point(2, 2), Point(3, 1), Point(4, 0));
        store.Used = 40_000_000_000;
        store.ForeignShadowCopies = 2;

        var (count, bytes, unknown) = Trimmer(store).Measure();

        Assert.Equal(3, count);
        Assert.Equal(0, bytes);
        Assert.True(unknown);
    }

    [Fact]
    public void An_unreadable_used_space_makes_the_size_unknown_but_still_counts_the_points()
    {
        var store = StoreWith(Point(1, 1), Point(2, 0));
        store.UsedUnreadable = true;

        Assert.Equal((1, 0L, true), Trimmer(store).Measure());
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
        Assert.Equal((0, 0L, false), Trimmer(store).Measure());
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

        // Only the trimmer's read-only count (to tell whether the used-space figure can be trusted) may name the class.
        var offenders = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(path => !Path.GetFileName(path).Equals("RestorePointTrimmer.cs", StringComparison.Ordinal))
            .Select(path => (path, text: File.ReadAllText(path)))
            .Where(f => f.text.Contains("vssadmin", StringComparison.OrdinalIgnoreCase)
                        || f.text.Contains("Win32_ShadowCopy", StringComparison.OrdinalIgnoreCase)
                        || f.text.Contains("shadowcopy", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetFileName(f.path))
            .ToList();

        Assert.True(offenders.Count == 0, "the cleanup must not name the shadow copy tool or classes: " + string.Join(", ", offenders));

        // The trimmer itself only ever reads them: one SELECT, no delete of any kind, never the tool.
        var trimmer = File.ReadAllText(Path.Combine(folder, "RestorePointTrimmer.cs"));
        Assert.DoesNotContain("vssadmin", trimmer, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Delete", trimmer, StringComparison.Ordinal);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(trimmer, "Win32_ShadowCopy").Count);
        Assert.Contains("SELECT VolumeName FROM Win32_ShadowCopy", trimmer, StringComparison.Ordinal);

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
