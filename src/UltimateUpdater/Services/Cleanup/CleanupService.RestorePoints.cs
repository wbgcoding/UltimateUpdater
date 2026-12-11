namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    /// <summary>The restore points of this machine; tests replace it with a fake.</summary>
    internal IRestorePointStore RestorePointStore { get; set; } = new WindowsRestorePointStore();

    /// <summary>How many restore points would go (every one but the newest) and about how much space they use. Reading
    /// them needs administrator rights, so an unelevated process reports nothing.</summary>
    private CleanupScanResult ScanRestorePoints()
    {
        if (!ElevationService.IsElevated)
            return new CleanupScanResult(0, 0, 0);

        var (count, bytes, sizeUnknown) = new RestorePointTrimmer(RestorePointStore, logging).Measure();
        return new CleanupScanResult(bytes, count, 0) { SizeUnknown = sizeUnknown };
    }

    /// <summary>Removes every restore point but the newest. Only in an elevated process: the restore API refuses anything else.</summary>
    private CleanupOutcome TrimRestorePoints(IProgress<CleanupProgress>? progress, CancellationToken cancellationToken) =>
        ElevationService.IsElevated
            ? new RestorePointTrimmer(RestorePointStore, logging).Trim(progress, cancellationToken)
            : CleanupOutcome.AdminRequired;
}
