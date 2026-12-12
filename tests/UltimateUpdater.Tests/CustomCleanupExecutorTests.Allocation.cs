using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

public partial class CustomCleanupExecutorTests
{
    /// <summary>Plants files whose content length differs from their allocation, plus one with a second name
    /// outside the folder, and returns what the folder occupies on the drive.</summary>
    private static long PlantUnevenFiles(CustomCleanupTask task, string outside)
    {
        AddFile(task.SourceFolder, "a.bin", 50_001);
        AddFile(task.SourceFolder, "b.bin", 70_003);
        Directory.CreateDirectory(Path.Combine(task.SourceFolder, "sub"));
        AddFile(Path.Combine(task.SourceFolder, "sub"), "c.bin", 9_000);
        var original = AddFile(outside, "shared.bin", 30_000);
        TestLinks.CreateHardLink(Path.Combine(task.SourceFolder, "alias.bin"), original);
        return TestSizes.AllocatedUnder(task.SourceFolder);
    }

    [Fact]
    public async Task The_preview_and_the_delete_report_the_same_allocation()
    {
        var task = NewTask();
        var expected = PlantUnevenFiles(task, Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName);
        Assert.NotEqual(50_001L + 70_003 + 9_000, expected);

        var preview = await _executor.MeasureAsync(task, CancellationToken.None);
        var result = await Run(task);

        Assert.Equal(4, preview.Files);
        Assert.Equal(expected, preview.Bytes);
        Assert.Equal(4, result.Files);
        Assert.Equal(expected, result.Bytes);
    }

    [Theory]
    [InlineData(CustomTaskZipMode.None)]
    [InlineData(CustomTaskZipMode.PerFile)]
    [InlineData(CustomTaskZipMode.OneArchive)]
    public async Task The_preview_and_the_move_report_the_same_allocation(CustomTaskZipMode zip)
    {
        var task = NewMove(zip);
        var expected = PlantUnevenFiles(task, Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName);

        var preview = await _executor.MeasureAsync(task, CancellationToken.None);
        var result = await Run(task);

        Assert.Equal(expected, preview.Bytes);
        Assert.Equal(4, result.Files);
        Assert.Equal(expected, result.Bytes);
    }
}
