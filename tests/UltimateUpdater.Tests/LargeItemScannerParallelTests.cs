using UltimateUpdater.Services.Cleanup.LargeItems;

namespace UltimateUpdater.Tests;

/// <summary>The storage usage scan with several worker threads: same answer as one thread, a snapshot that can be
/// read while it runs and only grows, and a stop that ends every worker.</summary>
[Trait("Layer", "Integration")]
public sealed class LargeItemScannerParallelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uu-large-par-" + Guid.NewGuid().ToString("N"));

    public LargeItemScannerParallelTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Plant(string relative, int kib)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[kib * 1024]);
    }

    /// <summary>A tree with distinct file sizes (no ties, so the top lists are fully determined): 12 top folders,
    /// each with 6 sub-folders, each with 4 files, plus loose files at several levels.</summary>
    private void PlantTree()
    {
        var size = 8;
        for (var a = 0; a < 12; a++)
        {
            Plant($@"top{a}\own{a}.bin", size += 3);
            for (var b = 0; b < 6; b++)
            {
                for (var c = 0; c < 4; c++)
                    Plant($@"top{a}\sub{b}\file{c}.bin", size += 5);
                Plant($@"top{a}\sub{b}\deep\leaf.bin", size += 7);
            }
        }

        Plant("rootfile.bin", 2048);
    }

    private static Task<LargeItemReport> Scan(string root, int parallelism, int top = 100, CancellationToken ct = default) =>
        LargeItemScanner.ScanAsync(root, top, parallelism, null, static (_, _) => false, ct);

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public async Task Several_workers_find_exactly_what_one_worker_finds(int workers)
    {
        PlantTree();

        var sequential = await Scan(_root, 1);
        var parallel = await Scan(_root, workers);

        Assert.NotEmpty(sequential.Files);
        Assert.NotEmpty(sequential.Folders);
        Assert.Equal(sequential.Unreadable, parallel.Unreadable);
        Assert.Equal(
            sequential.Files.Select(i => (i.Path, i.Bytes)), parallel.Files.Select(i => (i.Path, i.Bytes)));
        Assert.Equal(
            sequential.Folders.Select(i => (i.Path, i.Bytes)), parallel.Folders.Select(i => (i.Path, i.Bytes)));
    }

    [Fact]
    public async Task A_small_top_count_keeps_the_same_largest_items_in_both_modes()
    {
        PlantTree();

        var sequential = await Scan(_root, 1, top: 7);
        var parallel = await Scan(_root, 6, top: 7);

        Assert.Equal(7, parallel.Files.Count);
        Assert.Equal(sequential.Files.Select(i => i.Path), parallel.Files.Select(i => i.Path));
        Assert.Equal(sequential.Folders.Select(i => i.Path), parallel.Folders.Select(i => i.Path));
    }

    [Fact]
    public async Task A_snapshot_can_be_read_while_the_scan_runs_and_only_grows()
    {
        PlantTree();

        var scan = LargeItemScanner.Start(_root, 100, 4, static (_, _) => false, CancellationToken.None);
        var lastFiles = 0;
        var lastFolders = 0;
        long lastCount = 0;
        var reads = 0;
        while (!scan.Completion.IsCompleted)
        {
            var snapshot = scan.Snapshot();
            Assert.True(snapshot.Report.Files.Count >= lastFiles, "the file list shrank");
            Assert.True(snapshot.Report.Folders.Count >= lastFolders, "the folder list shrank");
            Assert.True(snapshot.FileCount >= lastCount, "the file counter went back");
            lastFiles = snapshot.Report.Files.Count;
            lastFolders = snapshot.Report.Folders.Count;
            lastCount = snapshot.FileCount;
            reads++;
        }

        var report = await scan.Completion;
        var final = scan.Snapshot();

        Assert.True(reads > 0);
        Assert.Equal(report.Files.Select(i => i.Path), final.Report.Files.Select(i => i.Path));
        Assert.Equal(report.Folders.Select(i => i.Path), final.Report.Folders.Select(i => i.Path));
        Assert.True(final.FileCount >= lastCount);
        Assert.True(final.Bytes > 0);
    }

    [Fact]
    public async Task The_drive_used_space_comes_with_the_scan()
    {
        var driveRoot = Path.GetPathRoot(Path.GetTempPath())!;
        using var cts = new CancellationTokenSource();
        var scan = LargeItemScanner.Start(driveRoot, 10, 2, static (_, _) => false, cts.Token);

        Assert.True(scan.UsedBytes > 0);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.Completion);
    }

    [Fact]
    public async Task A_stopped_scan_ends_every_worker_quickly()
    {
        for (var a = 0; a < 30; a++)
            for (var b = 0; b < 30; b++)
                Plant($@"d{a}\e{b}\f.bin", 4);

        using var cts = new CancellationTokenSource();
        var scan = LargeItemScanner.Start(_root, 100, 6, static (_, _) => false, cts.Token);
        cts.Cancel();

        var finished = await Task.WhenAny(scan.Completion, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.Same(scan.Completion, finished);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.Completion);
    }

    [Fact]
    public async Task A_missing_root_completes_with_an_empty_report()
    {
        var scan = LargeItemScanner.Start(Path.Combine(_root, "nope"), 10, 4, static (_, _) => false, CancellationToken.None);

        var report = await scan.Completion;

        Assert.Empty(report.Files);
        Assert.Empty(report.Folders);
        Assert.Empty(scan.Snapshot().Report.Files);
    }
}
