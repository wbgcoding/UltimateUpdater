using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// Installing: building and queueing a batch, the install loop and its handoff to the elevated worker,
/// Pre-flight, restart, queue panel and progress live in the MainViewModel.Install* files.
public partial class MainViewModel
{
    [ObservableProperty]
    private bool isInstalling;

    /// <summary>True once the batch's own automatic second attempt has started, so the queue panel can show it as a separate section. Reset on the next fresh batch.</summary>
    [ObservableProperty]
    private bool isSecondAttemptActive;

    partial void OnIsInstallingChanged(bool value)
    {
        RefreshRescanAvailability();
        RefreshSelectionState();
        InstallSelfUpdateCommand.NotifyCanExecuteChanged();

        // Deferred: whatever clears this flag finishes its own step first (clearing _installActivityRunning, handing queued rows to the next batch), and only then is the work really over.
        _dispatcher.InvokeAsync(ApplyWaitingSelfUpdateWhenIdle);

        // The batch loop calls BeginInstallProgress right alongside setting this flag, but nothing enforces that: whatever else flips it must find the queue and running strips already matching InstallBatch.
        SyncQueueRows();
        SyncRunningRows();

        // A new run starts the bar over: last run's red is old news.
        if (value)
            _taskbarFailed = false;
        RefreshTaskbar();
    }

    [RelayCommand]
    private async Task InstallSelected()
    {
        // Only what is on screen: a hidden row is one the user never agreed to.
        await EnqueueInstallAsync(VisibleRows.Where(u => u.IsSelected).ToList());
    }

    /// <summary>Rows waiting to be installed. Only ever touched on the UI thread (see RunInstallLoopAsync).</summary>
    private readonly List<UpdateRowViewModel> _installPending = [];

    /// <summary>True while any activity owns the shared install machinery (<see cref="InstallBatch"/>, <see cref="_installPending"/>, <see cref="_installCts"/>, the progress timer): the batch loop, an interactive retry or an uninstall. <see cref="IsInstalling"/> alone is not enough: an Install click on another row during a retry would start a second loop that resets the shared state. Each of the three entry points sets this before touching anything shared and clears it in its own <c>finally</c>. A click that lands meanwhile queues in <see cref="_installPending"/> for <see cref="HandOffPendingInstalls"/>.</summary>
    private bool _installActivityRunning;

    /// <summary>Uninstalls started while another activity owns the shared machinery. Each is its own concurrent <see cref="InstallQueue.RunAsync"/> run and takes no ownership of the token, the progress list or the flags.</summary>
    private int _sideUninstalls;

    /// <summary>The cancellation sources of the running side uninstalls, so Stop reaches them too.</summary>
    private readonly List<CancellationTokenSource> _sideUninstallCts = [];

    /// <summary>True once the owning activity has finished while a side uninstall still runs: the shared state stays up until both have ended.</summary>
    private bool _ownerEnded;

    /// <summary>The owner activity's closing step. With no side uninstall running it releases the shared state and returns true, so the caller hands queued rows to the next batch. Otherwise the last side uninstall releases it (see <see cref="EndSideUninstall"/>).</summary>
    private bool EndInstallActivity()
    {
        if (_sideUninstalls > 0)
        {
            _ownerEnded = true;
            RefreshInstallProgress();
            return false;
        }

        ReleaseInstallActivity();
        return true;
    }

    private void EndSideUninstall(CancellationTokenSource cts)
    {
        _sideUninstallCts.Remove(cts);
        cts.Dispose();
        _sideUninstalls--;

        if (_sideUninstalls == 0 && _ownerEnded)
        {
            ReleaseInstallActivity();
            HandOffPendingInstalls();
        }
        else
        {
            RefreshInstallProgress();
        }
    }

    /// <summary>The history run id of the install run in progress: created by the first thing that writes an entry for it (a skipped row before the queue starts, or the loop), shared by every turn and both elevation halves, dropped when the activity releases the shared machinery. Null while idle.</summary>
    private string? _installRunId;

    private string InstallRunId() => _installRunId ??= Guid.NewGuid().ToString("N");

    /// <summary>A run id handed out to skipped rows must not outlive a call that ended up starting nothing: the next run would reuse it. Only while no activity owns the machinery (then the id belongs to the running batch).</summary>
    private void DropIdleRunId()
    {
        if (!_installActivityRunning)
            _installRunId = null;
    }

    private void ReleaseInstallActivity()
    {
        _ownerEnded = false;
        _installRunId = null;
        IsInstalling = false;
        _installActivityRunning = false;
        _installTimer?.Stop();
        RefreshInstallProgress();
    }

    /// <summary>Turns the picked rows into the rows that really have to be installed. A row the table folded several sources into stands for one real installation per source; all of them are updated, best-ranked first, or the next scan would list the other copy again at the same version.</summary>
    private static IReadOnlyList<UpdateRowViewModel> Expand(IEnumerable<UpdateRowViewModel> rows)
    {
        var expanded = new List<UpdateRowViewModel>();

        foreach (var row in rows)
        {
            if (!expanded.Contains(row))
                expanded.Add(row);

            foreach (var partner in row.MergedPartners.Where(partner => !expanded.Contains(partner)))
                expanded.Add(partner);
        }

        return expanded;
    }

    /// <summary>True only when both versions are known and equal. No version info at all (a launcher row) never counts as current.</summary>
    private static bool IsAlreadyCurrent(UpdateItem item) =>
        item.InstalledVersion is not null
        && string.Equals(item.InstalledVersion, item.AvailableVersion, StringComparison.Ordinal);

    /// <summary>Adds rows to the install queue. Nothing running: starts the queue. A batch running: the rows start at once beside it, waiting only for a busy lane. Rows already done or in flight are skipped.</summary>
    private async Task EnqueueInstallAsync(IReadOnlyList<UpdateRowViewModel> rows) => await EnqueueInstallCoreAsync(rows, automaticRun: false);

    /// <summary>
    /// What <see cref="EnqueueInstallCoreAsync"/> did with the rows: the ones now queued and the ones skipped because a
    /// program they would replace is running. An automatic run reports both.
    /// </summary>
    internal sealed record InstallEnqueueResult(IReadOnlyList<UpdateRowViewModel> Queued, IReadOnlyList<UpdateRowViewModel> SkippedRunning)
    {
        public static InstallEnqueueResult Nothing { get; } = new([], []);
    }

    /// <summary>
    /// The body of <see cref="EnqueueInstallAsync"/>. <paramref name="automaticRun"/> is a run the app started by itself:
    /// it never shows a dialog (no pre-flight window, no notice about a self update that is being applied) and never closes a
    /// program: every row whose program is running is skipped with its reason and returns on the next scan.
    /// </summary>
    private async Task<InstallEnqueueResult> EnqueueInstallCoreAsync(IReadOnlyList<UpdateRowViewModel> rows, bool automaticRun)
    {
        // Scanning and installing do not collide: a scan reconciles the table rather than clearing it, DrainPendingItems reuses only Idle rows, and RemoveStaleRows leaves queued and running rows alone.
        if (RefusedWhileSelfUpdateApplies("Install", tellUser: !automaticRun))
            return InstallEnqueueResult.Nothing;

        var candidates = Expand(rows)
            .Where(row => row.CanInstall
                          && row.InstallState is RowInstallState.Idle or RowInstallState.Failed or RowInstallState.Cancelled
                          && !_installPending.Contains(row)
                          && !_reinstallingKeys.Contains(PackageKey(row.Item)))
            .ToList();
        if (candidates.Count == 0)
            return InstallEnqueueResult.Nothing;

        // The pre-flight dialog pumps messages, so a re-entrant click could queue the same row twice. Every row is re-checked against the conditions the candidates were built from, since its state may also have moved on meanwhile.
        var skippedBlocked = new List<UpdateRowViewModel>();

        // The pre-flight window counts as work for the self update: otherwise a cleanup ending while it is up would let the update start applying under the open dialog.
        List<UpdateRowViewModel> resolvedCandidates;
        _installPreflightsOpen++;
        try
        {
            resolvedCandidates = await ResolveInstallCandidatesAsync(candidates, skippedBlocked, automaticRun);
        }
        finally
        {
            _installPreflightsOpen--;
        }

        // The update may have started applying while the pre-flight window was up.
        if (RefusedWhileSelfUpdateApplies("Install", tellUser: !automaticRun))
        {
            DropIdleRunId();
            return new InstallEnqueueResult([], skippedBlocked);
        }

        var resolved = ResolveLiveRows(resolvedCandidates)
            .Where(row => row.CanInstall
                          && row.InstallState is RowInstallState.Idle or RowInstallState.Failed or RowInstallState.Cancelled
                          && !_installPending.Contains(row)
                          && !_reinstallingKeys.Contains(PackageKey(row.Item)))
            .ToList();

        // When the row's own data says installed and available versions match, running the installer again is a no-op nobody asked for: refused with one status line, like the auto-skipped-blocker message below.
        var toAdd = new List<UpdateRowViewModel>(resolved.Count);
        foreach (var row in resolved)
        {
            if (IsAlreadyCurrent(row.Item))
            {
                row.MarkNotInstalled(string.Format(Loc["InstallAlreadyCurrent"], row.Item.InstalledVersion));
                continue;
            }

            toAdd.Add(row);
        }

        if (toAdd.Count == 0 && skippedBlocked.Count == 0)
        {
            DropIdleRunId();
            // Nothing was queued; work that ended during the window may have been holding a waiting update back.
            ApplyWaitingSelfUpdateWhenIdle();
            return InstallEnqueueResult.Nothing;
        }

        // Only this batch's rows are sorted, critical first. The sort is stable, so rows tied on IsCritical keep their order; later rows append behind _installPending and a running batch is only extended.
        toAdd = toAdd.OrderByDescending(row => row.IsCritical).ToList();

        // A fresh run starts a clean progress list; joining rows extend the one showing.
        if (!_installActivityRunning)
        {
            InstallBatch.Clear();
            IsSecondAttemptActive = false;
        }

        // Rows skipped for a running program stay visible in this run's strip; added only now because the clear above belongs to the run they were skipped for.
        foreach (var row in skippedBlocked.Where(row => !_mergedAway.Contains(row) && !InstallBatch.Contains(row)))
            InstallBatch.Add(row);

        if (toAdd.Count == 0)
        {
            DropIdleRunId();
            ApplyWaitingSelfUpdateWhenIdle();
            return new InstallEnqueueResult([], skippedBlocked);
        }

        // One selection refresh for the whole batch: BeginInstall and the untick each re-walk every visible row, which is quadratic for a few hundred rows.
        _suppressSelectionRefresh = true;
        try
        {
            foreach (var row in toAdd)
            {
                row.BeginInstall();
                row.IsSelected = false;
                _installPending.Add(row);
                if (automaticRun)
                    _automaticRunRows.Add(row);
                else
                    _automaticRunRows.Remove(row);
                // Queued again after a removal from an admin job: its reports count again.
                lock (_removedFromElevatedJob)
                    _removedFromElevatedJob.Remove($"{row.Item.SourceId}:{row.Item.Id}");

                // A package folded into one row stays one row here: both sources are installed, but the hidden one gets no line in the strip.
                if (!_mergedAway.Contains(row))
                    InstallBatch.Add(row);
            }
        }
        finally
        {
            _suppressSelectionRefresh = false;
        }

        RefreshSelectionState();
        OnPropertyChanged(nameof(HeadlineText));
        OnPropertyChanged(nameof(HeadlineCriticalText));
        RefreshTrayStatus();

        _ = Background.Run(RunInstallLoopAsync(), _logging, "install loop");
        return new InstallEnqueueResult(toAdd, skippedBlocked);
    }

    /// <summary>A scan that finished while the pre-flight window was up may have replaced or removed a candidate's row. A replaced row offering the same version is swapped for the live one, any other stale row is dropped, or the entry would be orphaned while the live row stays installable. An unknown row counts as live only while it is still in the table, as a row or sub-row.</summary>
    private List<UpdateRowViewModel> ResolveLiveRows(IReadOnlyList<UpdateRowViewModel> rows)
    {
        var live = new List<UpdateRowViewModel>(rows.Count);
        foreach (var row in rows)
        {
            UpdateRowViewModel? target;
            if (!_rowsByKey.TryGetValue(PackageKey(row.Item), out var current))
                target = Updates.Contains(row) || Updates.Any(parent => parent.Children.Contains(row)) ? row : null;
            else if (ReferenceEquals(current, row))
                target = row;
            else if (string.Equals(current.AvailableVersion, row.AvailableVersion, StringComparison.Ordinal))
                target = current;
            else
                target = null;

            if (target is not null && !live.Contains(target))
                live.Add(target);
        }

        return live;
    }

    /// <summary>Test seam: replaces the pre-flight window so a test can simulate Start or Cancel and set each blocker line's <c>Choice</c> without a WPF window. Null in production, where <see cref="ShowInstallPreflight"/> opens <see cref="InstallPreflightWindow"/>.</summary>
    internal Func<InstallPreflightViewModel, bool>? InstallPreflightOverride { get; set; }

    /// <summary>Test seam for "close and continue": replaces the close and force-kill step. Null in production.</summary>
    internal Func<IReadOnlyList<string>, Task<bool>>? CloseBlockingProcessesOverride { get; set; }

    /// <summary>Test seam for the metered-connection check; the real probe reads the host's active connection.</summary>
    internal Func<bool>? IsMeteredOverride { get; set; }

    /// <summary>Test seam for the battery check; the real one reads <c>SystemInformation.PowerStatus</c>.</summary>
    internal Func<(System.Windows.Forms.PowerLineStatus Line, float BatteryLifePercent)>? PowerStatusOverride { get; set; }

    /// <summary>Checks what could spoil the batch before any row is queued, app-side and unelevated: a program the update would overwrite may be running (winget's Visual Studio exit code 8006), the disk may be too small, the connection metered or the battery low. Unattended runs (<see cref="App.IsUnattended"/>) skip these checks: a blocked row is skipped with its reason recorded. An automatic run (<paramref name="automatic"/>) is treated like the unattended branch and skips every blocked row, whatever the reason. Interactive with nothing to report: the candidates come back unchanged, no window. Otherwise one pre-flight window lists every warning and blocked group; Start returns the accepted rows, Cancel returns none.</summary>
    private async Task<List<UpdateRowViewModel>> ResolveInstallCandidatesAsync(
        IReadOnlyList<UpdateRowViewModel> candidates, List<UpdateRowViewModel> skipped, bool automatic = false)
    {
        var accepted = new List<UpdateRowViewModel>(candidates.Count);

        // First pass: detect only. Two rows waiting on the same running program (two Visual Studio components held up by devenv) are one decision, asked once per group below. One process snapshot per batch, off the UI thread: a full enumeration per row would repeat the work and block the window.
        var detections = await Task.Run(() =>
        {
            var runningProcessNames = _installBlockers.CaptureBatchSnapshot();
            return candidates
                .Select(row => (Row: row, Blocker: _installBlockers.Detect(row.Item, runningProcessNames)))
                .ToList();
        });

        var blocked = new List<(UpdateRowViewModel Row, Services.Install.BlockedInstall Blocker)>();

        foreach (var (row, blocker) in detections)
        {
            if (blocker is null)
            {
                accepted.Add(row);
                continue;
            }

            // Never asked about and never closed: it is the next run's job, not a failure. An automatic run asks nobody, so every blocked row is this kind.
            if (blocker.SkipOnly || automatic)
            {
                SkipRowInUse(row, blocker);
                skipped.Add(row);
                continue;
            }

            if (App.IsUnattended)
            {
                SkipBlockedRowUnattended(row, blocker.DisplayProgramName);
                skipped.Add(row);
                continue;
            }

            blocked.Add((row, blocker));
        }

        // An automatic run shows no window: the disk, connection and battery lines are the scheduler's conditions (it waits for them).
        if (App.IsUnattended || automatic)
            return accepted;

        var blockerLines = InstallPreflightLineViewModel.FromBlockedGroups(blocked);

        // Warnings come before the blocked-group questions.
        var lines = new List<InstallPreflightLineViewModel>();
        if (BuildDiskSpaceLine(candidates) is { } diskSpaceLine)
            lines.Add(diskSpaceLine);
        if (BuildMeteredLine(candidates) is { } meteredLine)
            lines.Add(meteredLine);
        if (BuildBatteryLine() is { } batteryLine)
            lines.Add(batteryLine);
        lines.AddRange(blockerLines);

        if (lines.Count == 0)
            return accepted;

        // The restore point is made only for an elevated batch with the setting on (InstallQueue), so the dialog mentions it only then.
        var restorePointRelevant = _settings.Current.Install.CreateRestorePoint
            && candidates.Any(row => InstallQueue.NeedsElevation(row.SourceId));
        var preflight = new InstallPreflightViewModel(lines, _logging, restorePointRelevant);
        if (!ShowInstallPreflight(preflight))
            return []; // Cancel: nothing queued, not even the rows nothing was wrong with.

        // One answer for every blocked group: the window asks once, not once per line.
        foreach (var line in blockerLines)
        {
            switch (preflight.BlockerChoice)
            {
                case ThreeWayChoice.Primary: // "Programm schließen und fortfahren"
                    // Rows are queued only once the blocking program is really gone; a declined force-kill or a survivor leaves them out, like "skip blocked".
                    if (await (CloseBlockingProcessesOverride
                                 ?? (names => CloseBlockingProcessesAsync(names, onlyInsideFolder: line.BlockedOnlyInsideFolder, programName: line.BlockedProgramName)))(line.BlockedProcessNames!))
                        accepted.AddRange(line.BlockedRows!);
                    else
                    {
                        SkipBlockedRowsStillOpen(line);
                        skipped.AddRange(line.BlockedRows!);
                    }

                    break;
                case ThreeWayChoice.Tertiary: // "Trotzdem versuchen"
                    accepted.AddRange(line.BlockedRows!);
                    break;
                case ThreeWayChoice.Secondary: // "Blockierte überspringen"
                case null: // never answered; the cautious reading is the same as Skip
                default:
                    SkipBlockedRowsStillOpen(line);
                    skipped.AddRange(line.BlockedRows!);
                    break;
            }
        }

        return accepted;
    }

    /// <summary>Unattended path, no dialog: the row is marked failed with the reason and recorded in history like any install outcome, never silently dropped.</summary>
    private void SkipBlockedRowUnattended(UpdateRowViewModel row, string blockingProgramName)
    {
        var message = string.Format(Loc["InstallBlockerAutoSkipped"], blockingProgramName);

        row.BeginInstall();
        row.ApplyInstallStatus(new InstallItemStatus(row.SourceId, row.Item.Id, 0, message, false, message));

        _history.Append(HistoryEntry.ForItem(row.Item, InstallAction.Install, success: false, error: message, runId: InstallRunId()));
    }

    /// <summary>A program that must not be closed (Git's own shells) uses the files the update would replace. The row ends Cancelled with the reason, not as a failure, so it never counts towards the repeated-failure flag and returns on the next scan.</summary>
    private void SkipRowInUse(UpdateRowViewModel row, Services.Install.BlockedInstall blocker)
    {
        var message = string.Format(Loc["InstallBlockerInUse"], blocker.DescribeProcesses());

        row.BeginInstall();
        row.ApplyInstallStatus(new InstallItemStatus(row.SourceId, row.Item.Id, 0, message, null, null)
        {
            IsCancelled = true,
        });

        _history.Append(HistoryEntry.ForItem(row.Item, InstallAction.Install, success: false, error: message, isCancelled: true, runId: InstallRunId()));
    }

    /// <summary>Interactive path: the user chose "skip blocked", or "close and continue" did not get the program closed. Each row shows Cancelled with the reason and gets one cancelled history entry. Not a failure.</summary>
    private void SkipBlockedRowsStillOpen(InstallPreflightLineViewModel line)
    {
        var message = string.Format(Loc["InstallBlockerSkippedStillOpen"], line.BlockedProgramName);

        foreach (var row in line.BlockedRows!)
        {
            row.BeginInstall();
            row.ApplyInstallStatus(new InstallItemStatus(row.SourceId, row.Item.Id, 0, message, null, null)
            {
                IsCancelled = true,
            });

            _history.Append(HistoryEntry.ForItem(row.Item, InstallAction.Install, success: false, error: message, isCancelled: true, runId: InstallRunId()));
        }
    }

    /// <summary>Completed when rows join the queue while <see cref="RunInstallLoopAsync"/> runs, so they start right away. Null while no loop runs.</summary>
    private TaskCompletionSource? _installWake;

    private async Task RunInstallLoopAsync()
    {
        // The batch that owned the shared state has ended and only a side uninstall keeps it up: this loop takes ownership back instead of leaving the new rows waiting.
        var takingOver = _installActivityRunning && _ownerEnded && _installWake is null;
        if (_installActivityRunning && !takingOver)
        {
            // A running loop starts the new rows at once, beside the run going.
            _installWake?.TrySetResult();
            RefreshInstallProgress();
            return;
        }

        // The loop outlives the call that started it and serves manual rows too: it must not inherit the mark of the automatic run that happened to start it. Only the turns of automatic rows enter it below.
        using var unmarked = BackgroundScope.Suppress();

        _ownerEnded = false;
        _installActivityRunning = true;
        _installCts?.Dispose();
        _installCts = new CancellationTokenSource();
        IsInstalling = true;
        RebootRequiredNotice = false;
        BeginInstallProgress();

        // Pairs with BatchFinished in the finally below, so a run's total duration is on record.
        _logging.Event(ActivityLog.Install, ActivityLog.BatchStarted(
            _installPending.Count, _installPending.Any(r => InstallQueue.NeedsElevation(r.SourceId))));

        try
        {
            // Rows queued during a run start their own run at once: the queue's lanes are shared across runs, so a package manager never runs two of its installs at a time while every other lane starts immediately.
            var running = new List<Task>();
            while (!_installCts.IsCancellationRequested)
            {
                // Set up before the pending rows are taken, so a row queued from here on wakes the wait below.
                _installWake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                var snapshot = _installPending.ToList();
                _installPending.Clear();

                if (snapshot.Count > 0)
                {
                    // One call per group of a turn (the rows of an automatic run, the rows the user queued): only the first is marked background work.
                    foreach (var group in snapshot.GroupBy(r => _automaticRunRows.Contains(r)).OrderBy(g => g.Key))
                        running.Add(StartInstallTurn(group.ToList(), automatic: group.Key, _installCts.Token));
                }

                if (running.Count == 0)
                    break;

                await Task.WhenAny(running.Append(_installWake.Task));
                foreach (var done in running.Where(t => t.IsCompleted).ToList())
                {
                    running.Remove(done);
                    try
                    {
                        await done;
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception ex)
                    {
                        // One turn failing must not end the others running beside it.
                        _logging.Error("Install batch failed", ex);
                    }
                }
            }

            // Stopped: the runs still going unwind on the same token; their rows close out before this one ends.
            foreach (var task in running)
            {
                try
                {
                    await task;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logging.Error("Install batch failed", ex);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Whatever failed, the finally below still has to close out every pending or held row instead of leaving them reading "queued".
            _logging.Error("Install batch failed", ex);
        }
        finally
        {
            _installWake = null;

            // Rows still waiting at Stop never ran and would stay "queued", so they are closed out here, the only place that knows they never reached the queue. The same holds for admin rows held back for the elevated batch. After a Stop, CancelInstall already settled every row waiting then; what is pending now was queued during the unwind and goes to a fresh batch below.
            var stopped = _installCts.IsCancellationRequested;
            if (!stopped)
            {
                foreach (var row in _installPending)
                    row.MarkNotInstalled(Loc["InstallCancelled"]);
                _installPending.Clear();
            }

            _logging.Event(ActivityLog.Install, ActivityLog.BatchFinished(
                InstallBatch.Count, DateTimeOffset.UtcNow - _installStartedAt));

            var released = EndInstallActivity();

            // Surface "installed, reboot pending" results once the batch is done.
            FinishRun(InstallBatch, stopped);

            // Held open by a running uninstall: that one hands the pending rows on when it ends.
            if (stopped && released)
                HandOffPendingInstalls();
        }
    }

    /// <summary>
    /// InstallQueue.RunAsync splits by elevation itself, starts both halves together and runs its automatic retry once after both. Admin rows of one turn go out in one elevated batch.
    /// The run captures the mark when it is called, so it holds for everything the run starts later.
    /// </summary>
    private Task StartInstallTurn(IReadOnlyList<UpdateRowViewModel> rows, bool automatic, CancellationToken cancellationToken)
    {
        var adminBatch = rows.Where(r => InstallQueue.NeedsElevation(r.SourceId));
        var userScope = rows.Where(r => !InstallQueue.NeedsElevation(r.SourceId));
        var items = userScope.Select(r => r.Item).Concat(adminBatch.Select(r => r.Item)).ToList();

        using var background = automatic ? BackgroundScope.Enter() : null;
        return _installQueue.RunAsync(items, cancellationToken, runId: InstallRunId());
    }

    /// <summary>Stops the batch. Rows still waiting are settled here as cancelled: the loop only sees the token at its next turn, and rows queued while the batch unwinds (an installer being killed, the elevated worker shutting down) belong to a new batch.</summary>
    [RelayCommand]
    private void CancelInstall()
    {
        _installCts?.Cancel();
        foreach (var sideCts in _sideUninstallCts.ToList())
            sideCts.Cancel();

        // A stop wins over a hold: the paused waits end by cancellation, and the next run starts running.
        _installQueue.Resume();
        foreach (var row in _installPending)
            row.MarkNotInstalled(Loc["InstallCancelled"]);
        _installPending.Clear();
        RefreshInstallProgress();
    }

    /// <summary>Called from the <c>finally</c> of every solo activity (interactive retry, uninstall) right after it clears <see cref="_installActivityRunning"/>. An Install click on another row meanwhile only sat in <see cref="_installPending"/>; this installs it now that the machinery is free.</summary>
    private void HandOffPendingInstalls()
    {
        if (_installPending.Count > 0)
            _ = Background.Run(RunInstallLoopAsync(), _logging, "install loop");
    }

    private static bool IsTerminalInstallState(RowInstallState state) =>
        state is RowInstallState.Succeeded or RowInstallState.Failed or RowInstallState.HandedOff
            or RowInstallState.Stuck or RowInstallState.NeedsManualWork or RowInstallState.Cancelled;
}
