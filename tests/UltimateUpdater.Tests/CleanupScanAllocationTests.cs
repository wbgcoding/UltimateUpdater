using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A size listed before a clean is the space the files take up on the drive, the unit the clean then
/// reports as freed: many small files, a single named file. A file with a second name outside the folder counts in
/// full in the scan (the listing carries no link count), while the clean frees only what no other name keeps.</summary>
[Trait("Layer", "Integration")]
public sealed class CleanupScanAllocationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uu-scan-alloc-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Plant(string relative, int length)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[length]);
        return path;
    }

    private static CleanupTarget TargetFor(string directory, params string[] files) =>
        new("test-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true,
            RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [directory],
            Files = files,
        };

    [Fact]
    public async Task A_directory_scan_lists_the_allocation_and_the_clean_frees_what_no_other_name_keeps()
    {
        var cache = Path.Combine(_root, "cache");
        for (var i = 0; i < 12; i++)
            Plant(Path.Combine("cache", $"small{i}.tmp"), 1_000 + i * 997);
        Plant(Path.Combine("cache", "deep", "big.tmp"), 100_001);
        var original = Plant("outside.dat", 40_000);
        TestLinks.CreateHardLink(Path.Combine(cache, "alias.tmp"), original);
        var expected = TestSizes.AllocatedUnder(cache);
        var logical = 100_001L + Enumerable.Range(0, 12).Sum(i => 1_000L + i * 997);
        Assert.NotEqual(logical, expected);

        var service = new CleanupService(new LoggingService());
        var target = TargetFor(cache);
        var scan = await service.ScanAsync(target, CancellationToken.None);
        var outcome = await service.CleanAsync(target, null, CancellationToken.None);

        Assert.Equal(expected + TestSizes.Allocated(original), scan.Bytes);
        Assert.Equal(expected, outcome.FreedBytes);
    }

    [Fact]
    public async Task A_single_named_file_is_listed_by_its_allocation()
    {
        var cache = Directory.CreateDirectory(Path.Combine(_root, "cache")).FullName;
        var file = Plant("MEMORY.DMP", 70_001);

        var scan = await new CleanupService(new LoggingService()).ScanAsync(TargetFor(cache, file), CancellationToken.None);

        Assert.Equal(TestSizes.Allocated(file), scan.Bytes);
    }

    [Fact]
    public void A_listing_below_the_link_check_floor_counts_a_second_name_in_full()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "cache")).FullName;
        var original = Plant("outside.dat", 40_000);
        TestLinks.CreateHardLink(Path.Combine(folder, "alias.tmp"), original);
        var full = TestSizes.Allocated(original);
        Assert.True(full > 0);
        Assert.True(full < AllocatedSizeListing.ScanLinkCheckFloorBytes);

        Assert.Equal(0, AllocatedSizeListing.Entries(folder, null).Single().Allocated);
        Assert.Equal(
            full, AllocatedSizeListing.Entries(folder, null, AllocatedSizeListing.ScanLinkCheckFloorBytes).Single().Allocated);
        Assert.Equal(
            full,
            new AllocatedSizeLookup(linkCheckFloor: AllocatedSizeListing.ScanLinkCheckFloorBytes)
                .Allocated(Path.Combine(folder, "alias.tmp"), 1));
    }

    [Fact]
    public async Task A_big_file_with_a_second_name_outside_the_tree_counts_0_and_the_small_ones_count_in_full()
    {
        var cache = Path.Combine(_root, "cache");
        long small = 0;
        for (var i = 0; i < 20; i++)
            small += TestSizes.Allocated(Plant(Path.Combine("cache", $"small{i}.tmp"), 2_000 + i * 811));
        var original = Plant("outside-big.dat", 1_048_576 + 5_000);
        TestLinks.CreateHardLink(Path.Combine(cache, "big.tmp"), original);
        var smallLinked = Plant("outside-small.dat", 30_000);
        TestLinks.CreateHardLink(Path.Combine(cache, "small-alias.tmp"), smallLinked);
        Assert.True(TestSizes.Allocated(original) >= AllocatedSizeListing.ScanLinkCheckFloorBytes);

        var scan = await new CleanupService(new LoggingService()).ScanAsync(TargetFor(cache), CancellationToken.None);

        Assert.Equal(small + TestSizes.Allocated(smallLinked), scan.Bytes);
    }
}
