using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// Performing the cleanup: the run loop, pause/stop and the phase and ring. Lanes, progress figures
/// and the elevated half live in the CleanupViewModel.Run* files.
public partial class CleanupViewModel
{
    /// <summary>Whether the dialog is on screen: the second gate on per-entry marking, set by the window and cleared by <see cref="WindowClosed"/>. Defaults to true so the view model works without a view.</summary>
    [ObservableProperty]
    private bool isWindowVisible = true;

    partial void OnIsWindowVisibleChanged(bool value)
    {
        // A report kept for a dialog that has gone says nothing worth applying.
        if (!value)
            _pendingEntryProgress.Clear();
    }

    /// <summary>The newest progress report per target, waiting for the tick (the third gate): a pass deleting hundreds of files a second has nothing to say that its newest report does not.</summary>
    private readonly Dictionary<CleanupItemViewModel, CleanupProgress> _pendingEntryProgress = [];

    private readonly System.Windows.Threading.DispatcherTimer _entryProgressTimer;

    [ObservableProperty]
    private CleanupPhase phase = CleanupPhase.Choosing;

    /// <summary>Progress of the cleaning run, 0-100. Drives the ring while <see cref="Phase"/> is Cleaning.</summary>
    [ObservableProperty]
    private double cleanPercent;

    /// <summary>What is being deleted right now.</summary>
    [ObservableProperty]
    private string currentItemText = string.Empty;

    [ObservableProperty]
    private long freedBytes;

    public string FreedText => FormatFreed(FreedBytes);

    /// <summary>The result figure, formatted. Shared with the dialog, which counts the number up to it at the end of a run.</summary>
    public static string FormatFreed(long bytes) => $"+{ByteSize.Format(bytes, Resources.Strings.Culture ?? CultureInfo.CurrentUICulture)}";

    /// <summary>The overall percentage, shown under the broom so the number is never lost behind it.</summary>
    public string CleanPercentText => PercentFormat.Format(CleanPercent);

    /// <summary>The ring's fill, 0-100: the selected share of the total while choosing, the run's progress while cleaning, full when done and, for a run the user stopped, where it got to (a stopped run never paints a full ring). Never NaN, and a tiny selection still shows a minimum sliver.</summary>
    public double RingPercent => Phase switch
    {
        CleanupPhase.Cleaning => CleanPercent,
        CleanupPhase.Finished => WasStopped ? CleanPercent : 100,
        _ => TotalBytes <= 0 || SelectedBytes <= 0
            ? 0
            : Math.Clamp(SelectedBytes * 100.0 / TotalBytes, 2, 100),
    };

    public bool IsChoosing => Phase == CleanupPhase.Choosing;
    public bool IsCleaning => Phase == CleanupPhase.Cleaning;

    /// <summary>The detail lists can be ticked only before a run is confirmed.</summary>
    public bool CanEditDetails => !IsCleaning && !_runClaimed;
    public bool IsFinished => Phase == CleanupPhase.Finished;

    /// <summary>Rescan stays on offer after a run: the dialog would otherwise end with no button at all.</summary>
    public bool ShowRescanButton => Phase is CleanupPhase.Choosing or CleanupPhase.Finished;

    /// <summary>A run in progress can be held or stopped. Stop ends the local pass between files and reaches the elevated helper; only a repair step already under way (sfc, DISM) finishes first, because killing it mid-write can damage the component store.</summary>
    [ObservableProperty]
    private bool isPaused;

    /// <summary>Which of the two hold buttons is up. Two buttons because <c>ui:Button.Icon</c> holds an element, not a bindable glyph name, so one button could not change its icon with its word.</summary>
    public bool ShowPauseButton => IsCleaning && !IsPaused;

    public bool ShowResumeButton => IsCleaning && IsPaused;

    partial void OnIsPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowPauseButton));
        OnPropertyChanged(nameof(ShowResumeButton));
    }

    [RelayCommand]
    private async Task TogglePauseAsync()
    {
        // A copy: a job can finish and drop out of the list while these are awaited.
        var jobs = _cleanJobs.ToList();

        // The gate decides, so the button follows at once. It is flipped before the elevated jobs are told, so a dead pipe still leaves the run resumable.
        try
        {
            if (IsPaused)
            {
                _pause.Resume();
                IsPaused = false;

                // Per job: one dead pipe must not stop the others from being told to resume.
                foreach (var job in jobs)
                    await TryAsync(job.ResumeAsync);
            }
            else
            {
                _pause.Pause();
                IsPaused = true;

                foreach (var job in jobs)
                    await TryAsync(job.PauseAsync);
            }
        }
        finally
        {
            IsPaused = _pause.IsPaused;
        }
    }

    /// <summary>Stops the run. The gate is opened first so a paused run notices the cancellation.</summary>
    [RelayCommand]
    private void Stop()
    {
        _pause.Resume();
        IsPaused = false;

        // The sfc and DISM steps are never killed (DISM mid-way through restoring the component store can leave it inconsistent), so the dialog says so. Only a repair that has really begun counts: a queued job is skipped when the stop reaches it.
        _stopRequested = true;
        IsStoppingRepair = Items.Any(i =>
            i.IsCleaning && i.Target.Kind == CleanupKind.SystemRepair && _startedRepairs.Contains(i));

        _cleanCts?.Cancel();
    }

    /// <summary>The repair rows whose tool has reported its first step: proof the repair began, as opposed to a row still waiting for the helper.</summary>
    private readonly HashSet<CleanupItemViewModel> _startedRepairs = [];

    /// <summary>Stop was pressed during the current run.</summary>
    private bool _stopRequested;

    /// <summary>A repair step is finishing after the user asked to stop, because it cannot be interrupted.</summary>
    [ObservableProperty]
    private bool isStoppingRepair;

    public string StoppingRepairText => LocalizationService.Instance["CleanupStoppingRepair"];

    /// <summary>Something is ticked that actually has something to free (or is Disk Cleanup).</summary>
    public bool CanClean =>
        Phase == CleanupPhase.Choosing
        && !_restoreInFlight
        && Items.Any(i => IsInRunScope(i) && (i.SelectedEntryBytes > 0 || i.IsAdminUnmeasured || i.Target.Kind != CleanupKind.Directories))
        // While a ticked recycle bin is re-measured for a new age filter, Clean waits for the new figure.
        && !(!IsScanning && Items.Any(i => IsInRunScope(i) && i.IsRecycleBin && i.IsScanning));

    /// <summary>Runs the cleanup. Only reached after the window showed the red confirmation; there is no automatic path to it.</summary>
    public async Task RunCleanupAsync()
    {
        // Phase turns to Cleaning only after the scan unwinds, so the claim is taken before the first await and held until the run is over.
        if (Phase != CleanupPhase.Choosing || _runClaimed || _restoreInFlight)
            return;

        // One cleanup at a time in the whole process. An unattended runner already holds the gate and passes its lease on; the window takes its own and says so when an automatic run holds it.
        var ownLease = RunGateLease is null ? CleanupRunGate.TryEnter("window") : null;
        if (RunGateLease is null && ownLease is null)
        {
            if (!Unattended)
                Dialogs.Info(Loc["CleanupBusyAutomatic"]);

            return;
        }

        _runClaimed = true;
        OnRunClaimChanged();

        // Taken before the first await: the user confirmed exactly this selection.
        _runSnapshot = TakeRunSnapshot();

        // A run changes what the prescan measured, so its result is no longer one to reuse.
        SetPrescanFinishedAt(null);
        try
        {
            await RunCleanupClaimedAsync();
        }
        finally
        {
            _runSnapshot = null;
            _runClaimed = false;
            OnRunClaimChanged();
            ownLease?.Dispose();
        }
    }

    /// <summary>What one ticked row hands to its clean, frozen when the run was confirmed.</summary>
    internal sealed record RunItemSelection(
        IReadOnlyList<string> LeftoverPaths,
        IReadOnlyList<RegistryFinding> RegistryFindings,
        IReadOnlyCollection<string> ExcludedPaths,
        IReadOnlyCollection<string>? ConfirmedEntryPaths,
        IReadOnlyList<string> DriverDeviceInstanceIds,
        IReadOnlyList<string> DriverPackageNames,
        IReadOnlyList<string> PythonVersionPaths);

    /// <summary>The ticked rows and their per-row selections as of the confirmed run; null outside a run.</summary>
    private Dictionary<CleanupItemViewModel, RunItemSelection>? _runSnapshot;

    private Dictionary<CleanupItemViewModel, RunItemSelection> TakeRunSnapshot() =>
        Items.Where(IsInRunScope).ToDictionary(i => i, SnapshotOf);

    private RunItemSelection SnapshotOf(CleanupItemViewModel item) => new(
        item.SelectedLeftoverPaths, item.RegistryFindings, ExcludedPathsForRun(item).ToList(),
        item.ConfirmedEntryPathsForRun?.ToList(), item.SelectedDriverDeviceInstanceIds,
        item.SelectedDriverPackageNames, item.SelectedOldPythonVersionPaths);

    /// <summary>The run's frozen selection for a row; a live read only when no run is active.</summary>
    private RunItemSelection SelectionFor(CleanupItemViewModel item) =>
        _runSnapshot is { } snapshot && snapshot.TryGetValue(item, out var frozen) ? frozen : SnapshotOf(item);

    /// <summary>Set from the first line of <see cref="RunCleanupAsync"/> to its last, on the UI thread.</summary>
    private bool _runClaimed;

    /// <summary>The claim covers the seconds before Phase turns to Cleaning: the dialog counts as busy then too, so Rescan cannot rewrite the rows about to be cleaned.</summary>
    private void OnRunClaimChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanEditDetails));
        NotifyRescanCanExecuteChanged();
    }

    /// <summary>File targets go to the recycle bin instead of being deleted outright (the Settings switch as it stood at run start). A target that needs elevation ignores it.</summary>
    private bool _recycleInsteadOfDeleteForRun;

    private async Task RunCleanupClaimedAsync()
    {
        // A recycle-bin re-measure still in flight must not swap the row's list after the user confirmed what it showed.
        if (_recycleBinRescanCts is { } rescan)
        {
            rescan.Cancel();
            _recycleBinRescanCts = null;
            foreach (var bin in Items.Where(i => i.IsRecycleBin && i.IsScanning))
                bin.IsScanning = false;
        }

        // Cancelling the token is only a request: the scan loop can still be mid-await and write into an item as the reset below runs, so the run waits for the scan task to finish first.
        _scanCts?.Cancel();
        await AwaitScanUnwindAsync(_scanTask);

        if (Phase != CleanupPhase.Choosing)
            return;

        // Exactly what was ticked when the run was confirmed.
        var selected = Items.Where(i => _runSnapshot?.ContainsKey(i) ?? IsInRunScope(i)).ToList();
        if (selected.Count == 0)
            return;

        // Read once at run start; the Settings window can change it while the dialog is open.
        _recycleInsteadOfDeleteForRun = _settings.Current.CleanupRecycleInsteadOfDelete;

        _cleanCts = CancellationTokenSource.CreateLinkedTokenSource(RunCancellation);
        _stopRequested = false;
        _startedRepairs.Clear();

        // Decided from what is ticked now: a target needing administrator rights ticked after the scan would otherwise run unelevated. Asks only when such a target is ticked and no helper runs.
        var elevationRefused = await EnsureElevationAsync(_cleanCts.Token);

        // Rows that waited for the rights are measured first, so the run starts from figures rather than blind.
        if (!elevationRefused)
            await MeasureUnmeasuredAdminRowsAsync(selected);

        // A gate left closed by the previous run would stop this one.
        _pause.Resume();
        IsPaused = false;

        var runTime = System.Diagnostics.Stopwatch.StartNew();
        _logging.Event(ActivityLog.Cleanup, $"start {selected.Count} targets");

        Phase = CleanupPhase.Cleaning;
        CleanPercent = 0;
        _liveFreedShown = 0;
        FreedBytes = 0;

        SkippedFiles = 0;
        SkippedBytes = 0;
        ProtectedFiles = 0;
        ProtectedBytes = 0;
        _retryCandidates.Clear();

        var elevatedTargets = ElevatedItems(selected);

        // Everything the run does not touch drops its capsule.
        foreach (var item in Items)
            item.RunState = CleanupTargetState.Idle;

        // With ResetBase ticked, "component-cleanup" is a subset and is dropped from the repair lane, so it must not count toward the ring.
        var superseded = selected
            .Where(i => LaneFor(i.Target.Kind) == CleanupLane.Repair)
            .Except(ApplyComponentCleanupSupersedeRule(selected.Where(i => LaneFor(i.Target.Kind) == CleanupLane.Repair).ToList()))
            .ToList();

        _runItems = selected.Except(superseded).ToList();
        StepItems = _runItems;
        WasStopped = false;
        StartRunClock();
        _progressThrottle.Reset();
        foreach (var item in _runItems)
        {
            item.IsWaiting = true;
            item.IsDone = false;
            item.Percent = 0;
            item.FreedBytes = 0;
            item.QuarantinedBytes = 0;
            item.QuarantineUserFolder = null;
            item.QuarantineMachineFolder = null;
            item.SkippedBytes = 0;
            item.ProtectedBytes = 0;
            item.RepairResult = null;
            item.SkipReason = null;
            item.DetailText = string.Empty;
            item.RunState = CleanupTargetState.Waiting;
            item.ResetEntryStates();
        }

        _pendingEntryProgress.Clear();
        _entryProgressTimer.Start();

        // Four lanes run concurrently. FILE: everything that only deletes files. REGISTRY: needs catalogue order but waits on the same restore-point task. SERVICING: DISM then sfc, strictly in that order (sfc restores from the store DISM repairs), and only after them Disk Cleanup, because all of them work in the component store behind one servicing lock. DEFRAG: drives one after another.
        var fileLane = selected.Where(i => LaneFor(i.Target.Kind) == CleanupLane.File).ToList();
        var registryLane = selected.Where(i => LaneFor(i.Target.Kind) == CleanupLane.Registry).ToList();
        var repairLane = ApplyComponentCleanupSupersedeRule(
            selected.Where(i => LaneFor(i.Target.Kind) == CleanupLane.Repair).ToList());
        var diskCleanupLane = selected.Where(i => LaneFor(i.Target.Kind) == CleanupLane.DiskCleanup).ToList();
        var defragLane = selected.Where(i => LaneFor(i.Target.Kind) == CleanupLane.Defrag).ToList();

        // The starting figure of the real-gain comparison, read before anything of this run touches the disk.
        RecordFreeBeforeRun();

        // One restore-point decision for the run, started before any lane so it runs in parallel with the repair, disk-cleanup and defrag lanes. Only the file lane removes anything, so only it waits on the result.
        var restorePointTask = NeedsRestorePointForRun(selected, elevationRefused)
            ? CreateRestorePointAsync(_cleanCts.Token)
            : Task.FromResult(false);

        var cancelled = false;
        try
        {
            // WhenAll waits for every task even when one ends early. The restore-point task is always one of them, so a repair-only run still observes its failure instead of reporting Finished early.
            await RunLanesConcurrentlyAsync(BuildRunLanes(
                () => Task.WhenAll(fileLane.Select(item => CleanOneAsync(item, elevatedTargets, _cleanCts.Token, restorePointTask))),
                () => RunLaneInOrderAsync(registryLane, elevatedTargets, _cleanCts.Token, restorePointTask),
                () => RunServicingLanesAsync(
                    () => RunLaneInOrderAsync(repairLane, elevatedTargets, _cleanCts.Token),
                    () => RunLaneInOrderAsync(diskCleanupLane, elevatedTargets, _cleanCts.Token)),
                () => RunLaneInOrderAsync(defragLane, elevatedTargets, _cleanCts.Token),
                restorePointTask));

            // Every lane is done: what was in use gets one more try before the result is shown.
            await RetryLockedFilesAsync(_cleanCts.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            CurrentItemText = string.Empty;
            CurrentGroupKey = null;
            CurrentAreaPercentText = string.Empty;
            _cleanJobs.Clear();
            _runItems = null;
            _pause.Resume();
            IsPaused = false;
            IsStoppingRepair = false;
            _startedRepairs.Clear();

            _entryProgressTimer.Stop();
            _pendingEntryProgress.Clear();

            // A target may swallow the stop (Disk Cleanup answers with WasStopped instead of throwing), so the lanes end normally. A run the user stopped that left a target stopped is still a stopped run, never "finished".
            if (!cancelled && _stopRequested && selected.Any(i => i.RunState == CleanupTargetState.Stopped))
                cancelled = true;

            foreach (var item in selected)
            {
                item.IsWaiting = false;
                item.IsCleaning = false;

                if (item.RunState != CleanupTargetState.Skipped)
                    item.DetailText = string.Empty;

                if (item.RunState == CleanupTargetState.Waiting)
                {
                    item.RunState = CleanupTargetState.Skipped;
                    item.ResolveEntryStates(completed: false);
                }
            }

            // A cancelled run must not paint a full ring: it reports what it freed before it stopped.
            if (!cancelled)
                CleanPercent = 100;

            StopRunClock();
            WasStopped = cancelled;

            // The run changed the disk: every affected drive is read again before the finished state shows.
            RefreshDriveFree();
            Phase = CleanupPhase.Finished;
            _logging.Event(
                ActivityLog.Cleanup,
                ActivityLog.CleanupFinished(FreedBytes, SkippedFiles, cancelled, runTime.Elapsed));

            RecordRun(selected, cancelled);
            RaiseRunCompleted(selected, cancelled, runTime.Elapsed);
            AnnounceCleanFinished();
        }
    }

    /// <summary>The targets this run is working through, so the ring can be recomputed from all of them.</summary>
    private IReadOnlyList<CleanupItemViewModel>? _runItems;

    /// <summary>One target, start to finish. Everything it reports lands on its own row; the ring is the mean of every row, so it is right whether targets run together or in turn. A failure is logged and the run carries on.</summary>
    private async Task CleanOneAsync(
        CleanupItemViewModel item,
        IReadOnlyCollection<CleanupItemViewModel> elevatedTargets,
        CancellationToken cancellationToken,
        Task<bool>? waitForRestorePoint = null)
    {
        // Only a target that removes something waits on the restore point.
        await WaitForRestorePointAsync(waitForRestorePoint, () => item.DetailText = Loc["CleanupRestorePointParallel"], cancellationToken);

        item.IsWaiting = false;
        item.IsCleaning = true;
        item.RunState = CleanupTargetState.Running;
        item.Percent = 0;
        item.FreedBytes = 0;
        item.QuarantinedBytes = 0;

        // What this target has told the run total so far: the total is the finished targets' outcomes plus the live part of each running one.
        long liveFreed = 0;

        // Added to every report: a local pass taking over from a dropped helper reports from zero again, while the helper's confirmed part stays in liveFreed.
        long reportBase = 0;
        var settled = false;

        var progress = new Progress<CleanupProgress>(report =>
        {
            // The first report of a repair step is sent as the step begins, which tells a running repair from a queued one. Reports of a finished row are ignored.
            if (item.IsCleaning && item.Target.Kind == CleanupKind.SystemRepair
                && _startedRepairs.Add(item) && _stopRequested)
                IsStoppingRepair = true;

            var reported = report.FreedBytes + reportBase;

            // A report is posted, so a last one can arrive after the target settled its figure.
            if (!settled && reported > liveFreed)
            {
                FreedBytes += reported - liveFreed;
                liveFreed = reported;
            }

            // Never backwards: the worker forwards reports unchanged and a repair percentage resets between DISM phases. Percent is reset to 0 before the callback is wired for a fresh target.
            item.Percent = Math.Max(item.Percent, report.Percent);
            item.FreedBytes = reported;
            if (!string.IsNullOrEmpty(report.CurrentItem))
                item.DetailText = report.CurrentItem;

            // The bar, percentage and line follow every report; only the per-row marking in the detail list is held to one pass per tick.
            ReportEntryProgress(item, report);

            RefreshRunProgress();
        });

        string? failureText = null;
        var ranLocally = false;

        // A target only an administrator can run is never started unelevated (DISM exit 740): it is skipped and the row says why.
        var frozen = SelectionFor(item);
        Task<CleanupOutcome> CleanLocallyAsync() => CleanupService.SkipsWithoutAdmin(item.Target, ElevationService.IsElevated)
            ? SkipForMissingAdmin()
            : item.Target.Kind == CleanupKind.LeftoverInstalls
                ? WithMachineLeftoversAsync(item, frozen.LeftoverPaths, CleanLocalCoreAsync(), cancellationToken)
                : CleanLocalCoreAsync();

        Task<CleanupOutcome> CleanLocalCoreAsync() => _service.CleanAsync(
            item.Target, progress, cancellationToken, _pause, _settings.Current.RegistryCleanup,
            frozen.LeftoverPaths, frozen.RegistryFindings, frozen.ExcludedPaths, _recycleInsteadOfDeleteForRun,
            item.RecycleBinMinAgeDays, frozen.DriverDeviceInstanceIds, frozen.DriverPackageNames,
            frozen.PythonVersionPaths, frozen.ConfirmedEntryPaths);

        Task<CleanupOutcome> SkipForMissingAdmin()
        {
            _logging.Warn($"Cleanup: '{item.Target.Id}' skipped, admin rights are required.");
            return Task.FromResult(CleanupOutcome.AdminRequired);
        }

        try
        {
            // The elevated helper owns the targets that need admin; the rest run here. A helper that dropped out falls back to a local pass.
            var outcome = item.Target is { Kind: CleanupKind.CustomTask, CustomTask.RunElevated: true }
                ? await CleanElevatedCustomTaskAsync(item.Target.CustomTask, cancellationToken)
                : elevatedTargets.Contains(item)
                    ? await CleanElevatedAsync(item, progress, cancellationToken) ?? await FallBackLocallyAsync()
                    : await CleanLocallyAsync();

            // What the helper confirmed before it dropped stays counted once; the local pass reports from zero on top of it.
            async Task<CleanupOutcome> FallBackLocallyAsync()
            {
                // A job dropped because of the stop answers with no result. That is a stop, not a lost helper: redoing the target here would run it after Stop.
                cancellationToken.ThrowIfCancellationRequested();

                ranLocally = true;
                var freedByHelper = liveFreed;
                reportBase = freedByHelper;
                var local = await CleanLocallyAsync();
                return local with { FreedBytes = local.FreedBytes + freedByHelper };
            }

            // A per-user interpreter's uninstaller must never run in the elevated worker (HKCU is user-writable; see PythonVersionCleanupExecutor). The elevated pass acts only on machine-wide rows, so this local pass handles per-user ones. Skipped after a stop, and when the fallback above already ran the local pass.
            if (item.Target.Kind == CleanupKind.OldPythonVersions && elevatedTargets.Contains(item) && !outcome.WasStopped && !ranLocally)
            {
                var localOutcome = await CleanLocallyAsync();
                outcome = new CleanupOutcome(
                    outcome.FreedBytes + localOutcome.FreedBytes,
                    outcome.DeletedFiles + localOutcome.DeletedFiles,
                    outcome.SkippedFiles + localOutcome.SkippedFiles,
                    outcome.SkippedBytes + localOutcome.SkippedBytes,
                    outcome.WasStopped || localOutcome.WasStopped,
                    ProtectedFiles: outcome.ProtectedFiles + localOutcome.ProtectedFiles,
                    ProtectedBytes: outcome.ProtectedBytes + localOutcome.ProtectedBytes);
            }

            // Files another program held get one more try once every lane is done.
            RememberInUseFiles(item, frozen, outcome);

            // The live part already counted is swapped for the outcome's own figure.
            settled = true;
            FreedBytes += outcome.FreedBytes - liveFreed;
            liveFreed = 0;
            SkippedFiles += outcome.SkippedFiles;
            SkippedBytes += outcome.SkippedBytes;
            ProtectedFiles += outcome.ProtectedFiles;
            ProtectedBytes += outcome.ProtectedBytes;
            item.FreedBytes = outcome.FreedBytes;
            item.QuarantinedBytes = outcome.QuarantinedBytes;
            item.QuarantineUserFolder = outcome.QuarantineUserFolder;
            item.QuarantineMachineFolder = outcome.QuarantineMachineFolder;
            item.ProtectedBytes = outcome.ProtectedBytes;
            item.SkippedBytes = outcome.SkippedBytes;
            item.RepairResult = outcome.RepairResult;
            item.BackupReference = outcome.RegistryBackupFileName ?? outcome.DriverBackupFolderName;

            // Driver cleanup exports into the elevated worker's own ProgramData staging folder (it must never resolve AppPaths); the copy into the data folder happens here, unelevated, best effort.
            if (outcome.DriverBackupFolderName is { Length: > 0 } folderName)
            {
                // Exported driver packages can be hundreds of MB: copied off the UI thread.
                var backupsRoot = Path.Combine(AppPaths.DataDirectory, "driver-backups");
                await Task.Run(() =>
                {
                    var copySource = DriverBackupStaging.ResolveExistingPath(folderName);
                    if (!AppPaths.TryCopyDirectory(copySource, Path.Combine(backupsRoot, folderName), out _))
                    {
                        _logging.Warn($"Driver cleanup: could not copy the backup folder '{folderName}' into the data folder.");
                        return;
                    }

                    // The data folder's copies are ours to trim; the ProgramData originals are trimmed by the elevated worker, the only side allowed to delete there.
                    DriverBackupStaging.PruneDataCopies(backupsRoot, folderName, _logging);
                });
            }

            // WasStopped (Disk Cleanup only) means the target swallowed its cancellation: it must not read "done" for a stopped run.
            if (outcome.NeedsAdmin)
            {
                // Never started: only an administrator can run it, and no helper took it over.
                item.RunState = CleanupTargetState.Skipped;
                item.SkipReason = new CleanupSkipReason("CleanupNeedsAdminSkipped");
                failureText = item.SkipReason.Text;
            }
            else if (outcome.BrowserRunning)
            {
                // The browser is open: nothing was touched, and the row says which one to close.
                item.RunState = CleanupTargetState.Skipped;
                item.SkipReason = new CleanupSkipReason("CleanupBrowserRunning", item.Target.Browser?.Browser.DisplayName);
                failureText = item.SkipReason.Text;
            }
            else if (outcome.SkipKey is { } skipKey)
            {
                // The tool the row needs is not available right now (Docker is not running): nothing was run.
                item.RunState = CleanupTargetState.Skipped;
                item.SkipReason = new CleanupSkipReason(skipKey);
                failureText = item.SkipReason.Text;
            }
            else if (outcome.TimedOut)
            {
                // Ended by the time limit: the row says why it freed nothing.
                item.RunState = CleanupTargetState.Skipped;
                item.SkipReason = TimedOutReason(item.Target.Kind);
                failureText = item.SkipReason.Text;
            }
            else if (outcome.Failed)
            {
                // A tool the target runs failed or never started: the row says why.
                item.RunState = CleanupTargetState.Skipped;
                item.SkipReason = FailedReason(outcome);
                failureText = item.SkipReason.Text;
            }
            else if (!outcome.WasStopped)
            {
                item.IsDone = true;
                item.Percent = 100;
                item.RunState = CleanupTargetState.Done;
            }
            else
            {
                item.RunState = CleanupTargetState.Stopped;
            }
        }
        catch (OperationCanceledException)
        {
            item.RunState = CleanupTargetState.Stopped;
            // A stop mid-target throws away the outcome, but what the reports confirmed is already in the total, so ring, history and the row's figure agree.
            settled = true;
            throw;
        }
        catch (Exception ex)
        {
            // One failing target must not stop the rest. Its row says "skipped", not "stopped", and does not read as finished.
            item.RunState = CleanupTargetState.Skipped;
            item.SkipReason = new CleanupSkipReason("CleanupTargetFailed");
            failureText = item.SkipReason.Text;
            _logging.Error($"Cleanup failed for '{item.Target.Id}'", ex);

            // Its outcome never arrived: take its live part back out so the failed target adds nothing, and clear the row's own reported figure so the section and history sums agree with the total.
            if (!settled)
                item.FreedBytes = 0;

            settled = true;
            FreedBytes -= liveFreed;
            liveFreed = 0;
        }
        finally
        {
            // In the finally: a target that threw would otherwise leave its row showing a running progress bar.
            item.IsCleaning = false;
            item.DetailText = failureText ?? string.Empty;

            _pendingEntryProgress.Remove(item);
            item.ResolveEntryStates(item.RunState == CleanupTargetState.Done);

            RefreshRunProgress();
        }
    }

    /// <summary>The row text of a target ended by its time limit; each kind names its own limit.</summary>
    internal static string TimedOutText(CleanupKind kind) => TimedOutReason(kind).Text;

    internal static CleanupSkipReason TimedOutReason(CleanupKind kind) => kind switch
    {
        CleanupKind.SystemRepair => new("CleanupToolTimedOut", MinutesOf(CleanupService.RepairStepTimeout)),
        CleanupKind.Defragmentation => new("CleanupToolTimedOut", MinutesOf(CleanupService.DefragLimit)),
        CleanupKind.DockerBuildCache => new("CleanupToolTimedOut", MinutesOf(CleanupService.DockerPruneTimeout)),
        _ => new("CleanupDiskCleanupTimedOut", MinutesOf(CleanupService.DiskCleanupLimit)),
    };

    private static string MinutesOf(TimeSpan limit) =>
        ((int)limit.TotalMinutes).ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>The row text of a target whose tool failed: its exit code, else that it could not be run. Codes outside the plain range (DISM's 0x800f0806 style) read as hex.</summary>
    internal static string FailedText(CleanupOutcome outcome) => FailedReason(outcome).Text;

    internal static CleanupSkipReason FailedReason(CleanupOutcome outcome)
    {
        if (outcome.ExitCode is not { } code)
            return new CleanupSkipReason("CleanupToolNotRun");

        var shown = code is < 0 or > 65535 ? $"0x{code:X8}" : code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new CleanupSkipReason("CleanupToolFailed", shown);
    }
}
