using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// The concurrent lanes a run dispatches its targets into, and the restore-point wait that gates them.
public partial class CleanupViewModel
{
    /// <summary>The lanes a selected target is dispatched into. Repair and DiskCleanup are both Windows servicing and run one after the other as one lane (see <see cref="RunServicingLanesAsync"/>), the others run at the same time.</summary>
    public enum CleanupLane
    {
        File,
        Registry,
        Repair,
        DiskCleanup,
        Defrag,
    }

    /// <summary>ResetBase already does everything the plain component cleanup does, so selecting both repeats a long pass for nothing: ResetBase wins and the plain row drops out of this run's repair lane. Pure and static so it is directly testable.</summary>
    internal static List<CleanupItemViewModel> ApplyComponentCleanupSupersedeRule(List<CleanupItemViewModel> repairLane) =>
        repairLane.Any(i => i.Target.Id == "component-resetbase")
            ? repairLane.Where(i => i.Target.Id != "component-cleanup").ToList()
            : repairLane;
    /// <summary>Which lane a target's kind runs in. Every <see cref="CleanupKind"/> is covered explicitly; an unknown kind throws rather than silently going nowhere. Registry-like kinds get their own lane for catalogue order but still await the restore-point task.</summary>
    internal static CleanupLane LaneFor(CleanupKind kind) => kind switch
    {
        CleanupKind.Directories or CleanupKind.RecycleBin
            or CleanupKind.AppCacheSweep or CleanupKind.LeftoverInstalls
            or CleanupKind.PipInstallLeftovers or CleanupKind.BrowserData
            or CleanupKind.DockerBuildCache or CleanupKind.CustomTask => CleanupLane.File,
        CleanupKind.RegistryCleanup or CleanupKind.DriverCleanup or CleanupKind.OldPythonVersions
            or CleanupKind.OldDotnetVersions or CleanupKind.RestorePoints => CleanupLane.Registry,
        // Never run as a lane (the row is not ticked); the registry lane is only its place in the catalogue order.
        CleanupKind.HibernationInfo => CleanupLane.Registry,
        CleanupKind.SystemRepair => CleanupLane.Repair,
        CleanupKind.DiskCleanup => CleanupLane.DiskCleanup,
        CleanupKind.Defragmentation => CleanupLane.Defrag,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Every CleanupKind must map to a lane."),
    };

    /// <summary>Whether the current selection would start a rotational-disk optimisation ("can take hours"); read by the window before <see cref="RunCleanupAsync"/> so the warning sits beside the red confirmation.</summary>
    public bool HasSelectedHddDefragTarget => Items.Any(i =>
        IsInRunScope(i) && i.Target.Kind == CleanupKind.Defragmentation && i.Target.MediaType == DriveMediaType.Hdd);

    /// <summary>Runs every lane at the same time. Pure orchestration with no service or pipe, so a test can prove the lanes overlap with fake delegates.</summary>
    internal static Task RunLanesConcurrentlyAsync(IReadOnlyList<Func<Task>> lanes) =>
        Task.WhenAll(lanes.Select(lane => lane()));

    /// <summary>Waits for a previous scan to stop touching <see cref="Items"/> before a run resets the same rows. Cancelling only requests it; the cancelled scan's <see cref="OperationCanceledException"/> is swallowed. Static so a bare fake task can test it.</summary>
    internal static async Task AwaitScanUnwindAsync(Task? scanTask)
    {
        if (scanTask is null)
            return;

        try
        {
            await scanTask;
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The lane functions one run hands to <see cref="RunLanesConcurrentlyAsync"/>. The restore-point task is appended as its own lane: the servicing and defrag lanes never wait on it, and without this a repair-only run could report Finished while it is still being created.</summary>
    internal static IReadOnlyList<Func<Task>> BuildRunLanes(
        Func<Task> fileLane, Func<Task> registryLane, Func<Task> servicingLane,
        Func<Task> defragLane, Task restorePointTask) =>
        [fileLane, registryLane, servicingLane, defragLane, () => restorePointTask];

    /// <summary>DISM, sfc and Disk Cleanup all work in the Windows component store and its servicing lock. Side by side Disk Cleanup (its "Update Cleanup" handler) waited on DISM until its own 30 minute limit on every run, so the repair steps go first and Disk Cleanup starts only after they have ended. A stop or a failure of the repair lane (an exception) skips Disk Cleanup; a repair step that merely failed or timed out does not, that is reported per row.</summary>
    internal static async Task RunServicingLanesAsync(Func<Task> repairLane, Func<Task> diskCleanupLane)
    {
        await repairLane();
        await diskCleanupLane();
    }

    /// <summary>Whether this run's Disk Cleanup must leave out its "Update Cleanup" handler: the component-store cleanup of the same run already covers it, and both together are what kept the servicing lock busy.</summary>
    internal static bool DiskCleanupSkipsUpdateCleanup(IEnumerable<CleanupItemViewModel> repairLane) =>
        repairLane.Any(i => i.Target.Id is "component-cleanup" or "component-resetbase");

    /// <summary>One lane's targets, strictly in the order given (catalogue order, which keeps DISM ahead of sfc). <paramref name="waitForRestorePoint"/> is passed through to every target; only the registry lane's caller supplies it.</summary>
    private async Task RunLaneInOrderAsync(
        IReadOnlyList<CleanupItemViewModel> lane, IReadOnlyCollection<CleanupItemViewModel> elevatedTargets,
        CancellationToken cancellationToken, Task<bool>? waitForRestorePoint = null)
    {
        foreach (var item in lane)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await CleanOneAsync(item, elevatedTargets, cancellationToken, waitForRestorePoint);
        }
    }

    /// <summary>The restore-point wait, a no-op when nothing is pending (so no waiting text when no restore point is due); only a genuinely pending task shows the text and is awaited.</summary>
    internal static async Task WaitForRestorePointAsync(
        Task<bool>? waitForRestorePoint, Action showWaitingText, CancellationToken cancellationToken)
    {
        if (waitForRestorePoint is not { IsCompleted: false })
            return;

        showWaitingText();
        await waitForRestorePoint.WaitAsync(cancellationToken);
    }
}
