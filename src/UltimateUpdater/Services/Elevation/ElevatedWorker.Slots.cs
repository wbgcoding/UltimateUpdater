using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Elevation;

// Lanes and exclusion slots: which jobs may run side by side and what a job waits on first.
public static partial class ElevatedWorker
{
    /// <summary>
    /// One lane per kind of machine-changing work. Installing serialises against installing and cleaning
    /// against cleaning, but an install and a cleanup run side by side. Measurements take no lane.
    /// The accepted trade: an installer and a cleanup can touch the same temp folder. The cleanup skips (and
    /// counts) every file another process holds open, and CleanupSafety protects the extraction roots of
    /// running single-file apps. A file the installer has not created yet is the residual risk.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Lanes = new();

    private static SemaphoreSlim LaneFor(string kind) =>
        Lanes.GetOrAdd(LaneNameFor(kind), _ => new SemaphoreSlim(1, 1));

    /// <summary>The lane a kind runs on: its own name, the startup lane for the startup kinds, and the registry cleanup
    /// lane for the two restore kinds (they write the same registry and staging areas that cleanup does).</summary>
    internal static string LaneNameFor(string kind) =>
        StartupWorker.IsStartupKind(kind) ? StartupWorker.LaneName
        : kind is CleanupRestoreWorker.RegistryJobKind or CleanupRestoreWorker.DriversJobKind ? "cleanup-registry"
        : kind;

    /// <summary>
    /// The cross-category exclusion on top of the per-kind lane: an elevated install only waits on the two
    /// cleanup kinds that touch the temp files an install unpacks (<see cref="ContendingCleanupKinds"/>).
    /// System repair and drive optimisation never touch that area and keep only their own lane.
    /// Modelled as a single-writer/many-readers lock: install is the sole writer
    /// (<see cref="InstallVsCleanupWriterLock"/> held outright), each contending cleanup kind is a reader
    /// (they contend for that lock as ONE group, via <see cref="_activeCleanupReaders"/>, guarded by its
    /// own tiny async mutex so the 0-to-1 and 1-to-0 transitions cannot race).
    /// </summary>
    private static readonly SemaphoreSlim InstallVsCleanupWriterLock = new(1, 1);

    private static readonly SemaphoreSlim CleanupReaderGate = new(1, 1);

    private static int _activeCleanupReaders;

    /// <summary>
    /// The only cleanup kinds that contend with an install: the app's own file deletion ("cleanup"), a custom
    /// task ("cleanup-custom-task") and Windows Disk Cleanup ("cleanup-diskcleanup"), because each can delete a
    /// temp file an install is unpacking. "cleanup-repair" (DISM/sfc), "cleanup-defrag" (drive optimisation) and
    /// "cleanup-registry" touch neither an install's staging area nor each other's, so they are left out
    /// (registry cleanup runs beside installs by product decision).
    /// </summary>
    private static readonly HashSet<string> ContendingCleanupKinds = new(StringComparer.Ordinal)
    {
        "cleanup",
        "cleanup-diskcleanup",
        CustomTaskWorker.JobKind,
        // Moving a program's folder out of Program Files must not race an install writing into it.
        CleanupWorker.LeftoverQuarantineKind,
    };

    /// <summary>
    /// Acquires the cross-category slot for one exclusive job: the writer lock for "install", a shared reader
    /// slot for a contending cleanup kind, or a no-op disposable for every other exclusive kind. Independent
    /// of <see cref="LaneFor"/> and of any real work, so it is testable by racing fabricated jobs.
    /// </summary>
    internal static async Task<IAsyncDisposable> AcquireMachineChangeSlotAsync(string kind, CancellationToken token)
    {
        // An uninstall changes the machine like an install does: the same writer lock, so a program removal never
        // runs beside an install or a file cleanup (Windows Installer allows one machine-wide change at a time).
        if (kind is "install" or "uninstall-program" or "uninstall-restore")
        {
            await InstallVsCleanupWriterLock.WaitAsync(token);
            return new WriterSlot();
        }

        if (!ContendingCleanupKinds.Contains(kind))
            return NoOpSlot.Instance;

        await EnterCleanupReaderAsync(token);
        return new ReaderSlot();
    }

    private static async Task EnterCleanupReaderAsync(CancellationToken token)
    {
        await CleanupReaderGate.WaitAsync(token);
        try
        {
            // Only the FIRST reader waits on the writer lock; later readers join the group already holding it.
            // Doing this under CleanupReaderGate stops a second reader from seeing "a reader is active" before the
            // first has finished acquiring the writer lock.
            if (_activeCleanupReaders == 0)
                await InstallVsCleanupWriterLock.WaitAsync(token);

            _activeCleanupReaders++;
        }
        finally
        {
            CleanupReaderGate.Release();
        }
    }

    private static async Task ExitCleanupReaderAsync()
    {
        await CleanupReaderGate.WaitAsync();
        try
        {
            if (--_activeCleanupReaders == 0)
                InstallVsCleanupWriterLock.Release();
        }
        finally
        {
            CleanupReaderGate.Release();
        }
    }

    private sealed class WriterSlot : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            InstallVsCleanupWriterLock.Release();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ReaderSlot : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await ExitCleanupReaderAsync();
    }

    private sealed class NoOpSlot : IAsyncDisposable
    {
        public static readonly NoOpSlot Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// The one extra exclusion beyond the install/cleanup pairing: "cleanup-repair" (DISM /RestoreHealth,
    /// component cleanup, sfc) runs freely beside an install, except an elevated install that contains a
    /// Windows Update item. Both use the servicing stack and can fail busy when run together.
    /// A plain mutual-exclusion lock, because exactly two kinds take it and neither is a "many readers"
    /// group: whichever gets there first holds it.
    /// </summary>
    private static readonly SemaphoreSlim RepairVsWindowsUpdateLock = new(1, 1);

    internal static async Task<IAsyncDisposable> AcquireRepairVsWindowsUpdateSlotAsync(ElevatedJob job, CancellationToken token)
    {
        if (job.Kind == "cleanup-repair" || (job.Kind == "install" && ContainsWindowsUpdateItem(job)))
        {
            await RepairVsWindowsUpdateLock.WaitAsync(token);
            return new RepairVsWindowsUpdateSlot();
        }

        return NoOpSlot.Instance;
    }

    /// <summary>
    /// Stops a worker's log-flush timer and waits (bounded) for a callback that is already running.
    /// <c>Timer.Dispose()</c> alone returns at once, so a callback still draining the log could write
    /// after the job's final drain and "done" line, or race it.
    /// </summary>
    internal static void StopLogFlushTimer(System.Threading.Timer timer)
    {
        var stopped = new ManualResetEvent(false);
        if (!timer.Dispose(stopped) || stopped.WaitOne(LogFlushStopWait))
        {
            stopped.Dispose();
            return;
        }

        // The callback is still running and signals this handle when it ends. Disposing it now would make that
        // signal throw on a thread-pool thread and take the worker down, so the handle is left for the finalizer.
    }

    internal static readonly TimeSpan LogFlushStopWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Takes every slot an exclusive job needs before its own lane. The servicing lock (repair versus a
    /// Windows Update install) comes FIRST and the cross-category slot second: an install that waits for a
    /// repair while already holding the writer slot would keep every file cleanup queued behind the whole
    /// repair plus the install. The repair side takes no cross-category slot, so the order cannot form a
    /// cycle. <paramref name="notifyWaiting"/> is called at most once, before the first wait that will
    /// really block, so the rows say why they sit at 0 %.
    /// </summary>
    internal static async Task<IAsyncDisposable> AcquireJobSlotsAsync(
        ElevatedJob job, Action notifyWaiting, CancellationToken token)
    {
        var told = false;
        if (job.Kind == "install" && ContainsWindowsUpdateItem(job) && RepairVsWindowsUpdateLock.CurrentCount == 0)
        {
            notifyWaiting();
            told = true;
        }

        var repair = await AcquireRepairVsWindowsUpdateSlotAsync(job, token);
        try
        {
            // Only while a contending cleanup reader group really holds the writer lock, not merely
            // whenever it is held: another install running ahead of this one has nothing to do with cleanup.
            if (!told && job.Kind == "install" && _activeCleanupReaders > 0)
                notifyWaiting();

            var cross = await AcquireMachineChangeSlotAsync(job.Kind, token);
            return new CompositeSlot(cross, repair);
        }
        catch
        {
            await repair.DisposeAsync();
            throw;
        }
    }

    private sealed class CompositeSlot(IAsyncDisposable first, IAsyncDisposable second) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await first.DisposeAsync();
            await second.DisposeAsync();
        }
    }

    private sealed class RepairVsWindowsUpdateSlot : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            RepairVsWindowsUpdateLock.Release();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Whether an "install" job's own payload names the Windows Update source. Read from the job about to
    /// run, never from a separate field. A payload that fails to deserialize, or any other kind, answers false.
    /// </summary>
    internal static bool ContainsWindowsUpdateItem(ElevatedJob job)
    {
        if (job.Kind != "install")
            return false;

        InstallJob? file;
        try
        {
            file = job.Payload.Deserialize<InstallJob>(JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }

        return file?.Items?.Any(i => string.Equals(i.SourceId, "windowsupdate", StringComparison.Ordinal)) == true;
    }
}
