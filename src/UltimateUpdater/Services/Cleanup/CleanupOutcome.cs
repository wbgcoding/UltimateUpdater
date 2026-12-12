namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The outcome of one target's cleanup. <paramref name="SkippedBytes"/> is what could NOT be removed
/// because something else had the file open, on a live Windows that is a normal, sizeable share of a temp
/// folder, so it is reported rather than quietly missing from the total.
/// <paramref name="WasStopped"/> is true only for a target that swallows its own cancellation instead of
/// letting it propagate (Disk Cleanup, it has to kill cleanmgr cleanly before returning); the caller uses
/// it to keep the row from reading "done" for a target that never actually finished.
/// <paramref name="RegistryBackupFileName"/> is set only by registry cleanup: the NAME (never a path) of the backup
/// file written before it deleted, which the history keeps so the removal can be put back.
/// <paramref name="DriverBackupFolderName"/> is set only by driver cleanup: the timestamped folder name the
/// elevated worker exported packages into under its own ProgramData staging root, so the unelevated caller
/// can best-effort copy that folder into the data folder afterwards. <paramref name="TimedOut"/> is true
/// when Disk Cleanup was ended because it ran past its time limit: not the user's Stop, and not a finished
/// run either, so the row has to say it failed.
/// <paramref name="ProtectedFiles"/> and <paramref name="ProtectedBytes"/> are the part of the skipped
/// figures that was refused (no access, or the safety check said no) rather than in use: without admin
/// rights that is most of a system folder, and calling it "in use" would send the user hunting for a
/// program that holds nothing.
/// <paramref name="NeedsAdmin"/> is true when the target was not started at all because only an
/// administrator can run it and this process is not one: the row must say so, never read "done".
/// <paramref name="RepairResult"/> is how a system file or image check ended; null for every other target and
/// when the tool's own verdict could not be read.
/// <paramref name="Failed"/> is true when an external tool the target runs (DISM, sfc, defrag, Disk Cleanup)
/// ended with an error, could not be started, or its setup was refused: the row must say so and never read
/// "done". <paramref name="ExitCode"/> is the tool's exit code when there was one to report; a timeout is
/// <paramref name="TimedOut"/>, not Failed.
/// <paramref name="BrowserRunning"/> is true when a browser row was not cleaned because that browser is open:
/// nothing was touched, and the row must say so instead of reading "done".
/// <paramref name="SkipKey"/> is the text key of the reason a row was left as it is without being a failure (a
/// tool the row needs is not available right now); null otherwise. Never carried over the elevated pipe.
/// <paramref name="InUsePaths"/> are the files a folder pass found in use by another program (capped at
/// <see cref="CleanupService.MaxInUsePaths"/>; never a refused or access-denied file), kept for the one second
/// attempt at the end of the run. Never carried over the elevated pipe: the worker retries on its own side.
/// <paramref name="QuarantinedBytes"/> is what the leftover programs row moved into the quarantine: a same-drive move that
/// frees nothing for 14 days, so it is never part of <paramref name="FreedBytes"/>.
/// <paramref name="QuarantineUserFolder"/> and <paramref name="QuarantineMachineFolder"/> are the NAMES (never paths) of the
/// quarantine folders that row moved into, so the history can offer the restore; null when that lane moved nothing.
/// </summary>
public readonly record struct CleanupOutcome(
    long FreedBytes, int DeletedFiles, int SkippedFiles, long SkippedBytes = 0, bool WasStopped = false,
    string? DriverBackupFolderName = null, bool TimedOut = false, int ProtectedFiles = 0, long ProtectedBytes = 0,
    bool NeedsAdmin = false, RepairResult? RepairResult = null, bool Failed = false, int? ExitCode = null,
    bool BrowserRunning = false, string? SkipKey = null, IReadOnlyList<string>? InUsePaths = null,
    string? RegistryBackupFileName = null, long QuarantinedBytes = 0,
    string? QuarantineUserFolder = null, string? QuarantineMachineFolder = null)
{
    /// <summary>A run that could not do its job: the tool or its setup failed, nothing was freed.</summary>
    public static CleanupOutcome Failure(int? exitCode = null) => new(0, 0, 0, Failed: true, ExitCode: exitCode);

    /// <summary>A target that was never started because it needs administrator rights.</summary>
    public static CleanupOutcome AdminRequired => new(0, 0, 0, NeedsAdmin: true);
}
