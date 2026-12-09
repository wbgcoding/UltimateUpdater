using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    /// <summary>Hands out a different free figure on every read, so a stale figure cannot pass for a fresh one.</summary>
    private sealed class CountingFreeReader
    {
        private long _reads;

        public long Reads => Interlocked.Read(ref _reads);

        public long? Read(string root) => 1_000_000_000L - Interlocked.Increment(ref _reads) * 1_000_000L;
    }

    private static CleanupTarget FolderTarget(string id, string folder) =>
        new(id, "x", "y", CleanupKind.Directories, DefaultEnabled: false, CleanupRiskLevel.Safe, "x")
        {
            Directories = [folder],
        };

    private static CleanupTarget DefragTarget(string drive) =>
        new("defrag-" + drive, "x", "y", CleanupKind.Defragmentation, DefaultEnabled: false, CleanupRiskLevel.Safe, "x")
        {
            DriveLetter = drive + ":",
        };

    private CleanupViewModel CreateWithTargets(params CleanupTarget[] targets)
    {
        var logging = new LoggingService();
        var viewModel = new CleanupViewModel(
            new RecordingCleanupService(logging), logging, CreateSettings(), history: CreateHistory(),
            catalogBuilder: _ => targets);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        viewModel.IsLocalFixedReader = _ => true;
        return viewModel;
    }

    [Fact]
    public async Task Free_space_is_read_again_after_a_run()
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;
        var reader = new CountingFreeReader();
        var viewModel = CreateWithTargets(FolderTarget("one", Path.Combine(Path.GetTempPath(), "wu-df-one")));
        viewModel.FreeBytesReader = reader.Read;
        viewModel.RefreshDriveFree();
        var atOpen = viewModel.DriveFree[0].FreeBytes;

        await viewModel.StartScanAsync().WaitAsync(TimeSpan.FromSeconds(30));
        var afterScan = viewModel.DriveFree[0].FreeBytes;
        Assert.NotEqual(atOpen, afterScan);

        viewModel.Items[0].IsSelected = true;
        await viewModel.RunCleanupAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.NotEqual(afterScan, viewModel.DriveFree[0].FreeBytes);
        Assert.True(viewModel.IsFinished);
    }

    [Fact]
    public void Ticking_rows_reads_the_disk_only_when_the_set_of_drives_changes()
    {
        var viewModel = CreateWithTargets(
            FolderTarget("a", @"C:\wu-df-a"), FolderTarget("b", @"C:\wu-df-b"), DefragTarget("D"));
        var reader = new CountingFreeReader();
        viewModel.FreeBytesReader = reader.Read;
        viewModel.RefreshDriveFree();
        var baseline = reader.Reads;

        viewModel.Items[0].IsSelected = true;
        viewModel.Items[1].IsSelected = true;
        Assert.Equal(baseline, reader.Reads);

        viewModel.Items[2].IsSelected = true;
        Assert.True(reader.Reads > baseline);
        Assert.Contains(viewModel.DriveFree, d => d.Caption == "D:");

        var afterDrive = reader.Reads;
        viewModel.Items[0].IsSelected = false;
        Assert.Equal(afterDrive, reader.Reads);
    }

    [Fact]
    public void The_header_lists_at_most_four_drives_and_counts_the_rest()
    {
        var viewModel = CreateWithTargets(
            DefragTarget("D"), DefragTarget("E"), DefragTarget("F"), DefragTarget("G"), DefragTarget("H"));
        viewModel.FreeBytesReader = new CountingFreeReader().Read;
        foreach (var item in viewModel.Items)
            item.IsSelected = true;

        // System drive + D..H = six; the header shows the system line, three more, and "+2".
        Assert.Equal(3, viewModel.OtherDriveLines.Count);
        Assert.True(viewModel.HasMoreDrives);
        Assert.Contains("2", viewModel.MoreDrivesText);
        Assert.StartsWith("D: ", viewModel.OtherDriveLines[0]);
    }
}
