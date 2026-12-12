using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>The run: confirm, remove every ticked entry through the runner, show each row's state, stop on request.</summary>
public sealed partial class UninstallerViewModel
{
    private UninstallRunner? _runner;
    private CancellationTokenSource? _runCts;
    private SynchronizationContext? _uiContext;

    /// <summary>True once the runner was started: from then on Stop goes to it. Before (the restore point step), Stop cancels the run token instead.</summary>
    private bool _removalsStarted;

    /// <summary>Asks the user before a run, with the rows about to go. Replaced by tests; the default is the confirmation window.</summary>
    public Func<IReadOnlyList<UninstallRowViewModel>, bool> Confirm
    {
        get => _confirm ??= rows => Dialogs.ConfirmUninstall(BuildConfirmation(rows));
        set => _confirm = value;
    }

    private Func<IReadOnlyList<UninstallRowViewModel>, bool>? _confirm;

    /// <summary>Asks whether to remove anyway when no restore point could be created. Replaced by tests; the default is the themed confirm dialog.</summary>
    public Func<bool> ConfirmWithoutRestorePoint { get; set; } = () =>
        Dialogs.Confirm(
            LocalizationService.Instance["UninstallerRestorePointFailed"], string.Empty,
            LocalizationService.Instance["UninstallerRestorePointFailedButton"], destructive: true);

    /// <summary>What the restore point step says: "Creating a restore point..." while it runs, "Using the restore point from ..." when one within 24 hours covers the run, else empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRestorePointText))]
    private string restorePointText = string.Empty;

    public bool HasRestorePointText => RestorePointText.Length > 0;

    /// <summary>"Windows asks for admin rights for: 1 uninstall" while that prompt is up; empty otherwise. Only while a run is on: the helper is shared with the other windows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasElevationPromptText))]
    private string elevationPromptText = string.Empty;

    public bool HasElevationPromptText => ElevationPromptText.Length > 0;

    private void OnElevationPromptChanged(string text)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            ApplyElevationPrompt(text);
        else
            dispatcher.BeginInvoke(() => ApplyElevationPrompt(text));
    }

    /// <summary>Stops listening to the backend once the window is gone; the backend hooks the shared helper only while someone listens.</summary>
    internal void DetachFromBackend() => _backend.ElevationPromptChanged -= OnElevationPromptChanged;

    private void ApplyElevationPrompt(string text) => ElevationPromptText = text.Length == 0 || IsRunning ? text : string.Empty;

    [ObservableProperty]
    private bool isRunning;

    partial void OnIsRunningChanged(bool value)
    {
        OnBusyChanged();
        NoteTaskbarRunChange(value);
    }

    /// <summary>True from the end of the removals until the cache is saved and the leftover scan is over: the window is still busy then, so it is never rebuilt over the run's result.</summary>
    [ObservableProperty]
    private bool isFinishing;

    partial void OnIsFinishingChanged(bool value) => OnBusyChanged();

    partial void OnIsScanningLeftoversChanged(bool value) => OnBusyChanged();

    partial void OnIsRemovingLeftoversChanged(bool value) => OnBusyChanged();

    /// <summary>The removals or the leftover work started or ended: every command that waits for both is asked again.</summary>
    private void OnBusyChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(HasPendingProgress));
        OnPropertyChanged(nameof(CanRemoveLeftovers));
        UpdateSelectionState();
        RemoveLeftoversCommand.NotifyCanExecuteChanged();
        SearchLeftoversCommand.NotifyCanExecuteChanged();

        if (!IsBusy && _pendingMerge is { } pending)
            MergeListings(pending);
    }

    /// <summary>True from the moment Stop was pressed until the run ends: the running removals finish, no further one starts.</summary>
    [ObservableProperty]
    private bool isStopping;

    /// <summary>The task of the current run, so a test (or a closing app) can await it.</summary>
    public Task? RunTask { get; private set; }

    /// <summary>The current or last run as the progress window shows it; null until a run was confirmed. A new run replaces it.</summary>
    [ObservableProperty]
    private UninstallProgressViewModel? progress;

    /// <summary>Asked to show the progress window of a run that just started. Set by whoever owns windows (the main view model); tests leave it empty.</summary>
    public Action<UninstallProgressViewModel>? ProgressRequested { get; set; }

    /// <summary>Asked to restart the PC after a run left programs waiting for it; the argument names the programs. Set by whoever owns the countdown window (the main view model): while it is empty the progress window offers no restart button.</summary>
    public Func<string, Task>? RestartRequest { get; set; }

    /// <summary>True while the progress window still has something to say or ask: a run, its wrap-up or a leftover step. The list window then offers "Show progress" in place of the Uninstall button.</summary>
    public bool HasPendingProgress => Progress is not null && (IsBusy || HasLeftovers);

    partial void OnProgressChanged(UninstallProgressViewModel? oldValue, UninstallProgressViewModel? newValue)
    {
        oldValue?.Dispose();
        OnPropertyChanged(nameof(HasPendingProgress));
    }

    private void StartProgress(IReadOnlyList<UninstallRowViewModel> rows)
    {
        var started = Progress = new UninstallProgressViewModel(this, rows);
        try
        {
            ProgressRequested?.Invoke(started);
        }
        catch (Exception ex)
        {
            // The run does not depend on its window.
            _logging.Warn($"Uninstall progress window could not open: {ex.Message}");
        }
    }

    /// <summary>Brings the progress window of the run back (it was closed or sits behind other windows).</summary>
    [RelayCommand]
    private void ShowProgress()
    {
        if (Progress is { } current)
            ProgressRequested?.Invoke(current);
    }

    /// <summary>The confirmation window's content for these rows: the list, the freed size, the restore point line, the acknowledge sentence.</summary>
    internal UninstallConfirmViewModel BuildConfirmation(IReadOnlyList<UninstallRowViewModel> rows) =>
        new(rows, UninstallRestorePointPolicy.Wanted(
            _backend.BackupMode,
            rows.Any(row => row.Listing.Plan is { IsRunnable: true, Elevated: true }),
            rows.Any(row => row.IsRisky)));

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private Task UninstallSelected()
    {
        if (IsBusy || !IsListConfirmed)
            return Task.CompletedTask;

        var selected = SelectedRows;
        if (selected.Count == 0)
            return Task.CompletedTask;

        // This app's own row is never part of the run: it starts its own uninstaller after the others are done.
        var own = selected.FirstOrDefault(row => row.IsOwn);
        var rows = own is null ? selected : [.. selected.Where(row => !row.IsOwn)];
        if (rows.Count > 0 && !Confirm(rows))
            return Task.CompletedTask;

        return RunTask = rows.Count > 0 ? RunAsync(rows, own) : SelfUninstallOnlyAsync(own!);
    }

    private async Task RunAsync(IReadOnlyList<UninstallRowViewModel> rows, UninstallRowViewModel? own = null)
    {
        _uiContext = SynchronizationContext.Current;
        IsRunning = true;
        IsStopping = false;
        _removalsStarted = false;
        ClearLeftovers();
        // A row an earlier run removed keeps its state: it is gone, it is never reset to something that can be ticked again.
        foreach (var row in _all.Where(row => !row.IsDone))
        {
            row.Reason = null;
            row.WasRefused = false;
            row.ResultDetail = null;
            row.State = UninstallRowState.Idle;
        }

        foreach (var row in rows)
            row.State = UninstallRowState.Waiting;

        StartProgress(rows);

        var byEntry = rows.ToDictionary(row => row.Entry);
        var runner = _runner = _backend.CreateRunner(entry => byEntry[entry].Listing.Plan);
        using var cts = _runCts = new CancellationTokenSource();
        if (!await PrepareRestorePointAsync(rows, cts.Token))
        {
            // Nothing was removed: the rows go back to what they were and no summary appears.
            foreach (var row in rows)
                row.State = UninstallRowState.Idle;

            _runner = null;
            _runCts = null;
            IsStopping = false;
            IsRunning = false;
            return;
        }

        _removalsStarted = true;
        _progressThrottle.Reset();
        var stopped = false;
        var startedAt = new System.Collections.Concurrent.ConcurrentDictionary<InstalledProgramEntry, long>();
        try
        {
            var results = await Task.Run(
                () => runner.RunAsync(
                    rows.Select(row => row.Entry).ToList(),
                    update =>
                    {
                        LogUpdate(byEntry, startedAt, update);
                        Post(() =>
                        {
                            ApplyUpdate(byEntry, update);
                            AnnounceUninstallProgress(rows);
                        });
                    },
                    cts.Token));

            // The row shows only the short reason; the tool's own words and the exit code go to the log.
            foreach (var failed in results.Where(result => result.Outcome == UninstallOutcome.Failed))
            {
                _logging.Warn(
                    $"Uninstall of '{failed.Entry.Name}' failed: {failed.Reason} (exit code {failed.ExitCode?.ToString() ?? "none"}"
                    + (string.IsNullOrWhiteSpace(failed.Detail) ? ")" : $", {failed.Detail})"));
            }

            Post(() =>
            {
                foreach (var result in results)
                {
                    ApplyResult(byEntry[result.Entry], result);
                    if (result.Outcome is UninstallOutcome.Removed or UninstallOutcome.NeedsRestart)
                        _backend.RecordRemoved(result.Entry);
                }
            });
            await FlushAsync();
        }
        catch (Exception ex)
        {
            _logging.Warn($"Uninstall run failed: {ex.Message}");
            foreach (var row in rows.Where(row => row.State is UninstallRowState.Waiting or UninstallRowState.Running))
            {
                row.Reason = ex.Message;
                row.State = UninstallRowState.Failed;
            }
        }
        finally
        {
            SetTicked(_all.Where(row => row.IsSelected), false);
            _runner = null;
            _runCts = null;
            stopped = IsStopping;
            AnnounceUninstallFinished(rows);
            IsStopping = false;

            // Finishing is raised before the run flag drops, so the window is busy without a gap until the leftover scan is over.
            IsFinishing = true;
            IsRunning = false;
            RunFinished = true;
        }

        try
        {
            // The next start's head start: what is still installed after this run, not the rows the run just removed.
            await SaveCacheAsync(
                _all.Where(row => row.State is not (UninstallRowState.Removed or UninstallRowState.NeedsRestart)).Select(row => row.Listing));

            // The app's own removal comes last; once it starts the app closes, so there is no leftover step.
            // A run the person stopped never goes on to close the app, even when Stop came during the last removal.
            if (own is not null && !stopped && rows.All(row => row.State is UninstallRowState.Removed or UninstallRowState.NeedsRestart or UninstallRowState.Failed)
                && await SelfUninstallAsync(own))
            {
                return;
            }

            // A driver package or a Windows update leaves no program folders or keys to look for.
            await ScanLeftoversAsync([.. rows.Where(row => row.State == UninstallRowState.Removed
                && row.Entry.Kind is not (UninstallEntryKind.Driver or UninstallEntryKind.WindowsUpdate))]);
        }
        finally
        {
            IsFinishing = false;
        }
    }

    /// <summary>
    /// The restore point before the removals, when the setting and the ticked rows call for one. False when no restore
    /// point could be made and the person chose not to go on. A reused one (within 24 hours) is only said.
    /// </summary>
    private async Task<bool> PrepareRestorePointAsync(IReadOnlyList<UninstallRowViewModel> rows, CancellationToken cancellationToken)
    {
        RestorePointText = string.Empty;
        var step = await UninstallRestorePointStep.RunAsync(
            _backend,
            anyElevated: rows.Any(row => row.Listing.Plan is { IsRunnable: true, Elevated: true }),
            anyRisky: rows.Any(row => row.IsRisky),
            ConfirmWithoutRestorePoint,
            _logging,
            onCreating: () => RestorePointText = Loc["InstallRestorePointStep"],
            cancellationToken);

        RestorePointText = step.ReusedAt is { } at
            ? string.Format(Loc["UninstallerRestorePointReused"], at.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentUICulture))
            : string.Empty;

        return step.Proceed;
    }

    private void Post(Action action)
    {
        if (_uiContext is null)
            action();
        else
            _uiContext.Post(_ => action(), null);
    }

    /// <summary>Lets every update posted before this call run first.</summary>
    private Task FlushAsync()
    {
        if (_uiContext is null)
            return Task.CompletedTask;

        var done = new TaskCompletionSource();
        _uiContext.Post(_ => done.TrySetResult(), null);
        return done.Task;
    }

    /// <summary>
    /// The activity log's account of one removal: the start, then how it ended. Runs on the runner's thread, in the order the
    /// updates arrive, so the file reads like the run; a removal that never started (stopped before its turn) says nothing.
    /// </summary>
    private void LogUpdate(
        Dictionary<InstalledProgramEntry, UninstallRowViewModel> byEntry,
        System.Collections.Concurrent.ConcurrentDictionary<InstalledProgramEntry, long> startedAt,
        UninstallEntryUpdate update)
    {
        if (!byEntry.TryGetValue(update.Entry, out var row))
            return;

        var entry = update.Entry;
        if (update.State == UninstallEntryState.Running)
        {
            startedAt[entry] = System.Diagnostics.Stopwatch.GetTimestamp();
            _logging.Event(ActivityLog.Uninstall, ActivityLog.UninstallStarted(entry.Kind, entry.Name, row.Listing.Plan.Elevated));
            return;
        }

        if (update.State != UninstallEntryState.Done || update.Result is not { } result)
            return;

        TimeSpan? took = startedAt.TryRemove(entry, out var begun) ? System.Diagnostics.Stopwatch.GetElapsedTime(begun) : null;
        switch (result.Outcome)
        {
            case UninstallOutcome.Removed:
                _logging.Event(ActivityLog.Uninstall, ActivityLog.UninstallSucceeded(entry.Name, took));
                break;
            case UninstallOutcome.NeedsRestart:
                _logging.Event(ActivityLog.Uninstall, ActivityLog.UninstallNeedsRestart(entry.Name));
                break;
            case UninstallOutcome.Failed:
                _logging.EventFailed(ActivityLog.Uninstall, ActivityLog.UninstallFailed(entry.Name, result.Reason, result.ExitCode));
                break;
        }
    }

    private static void ApplyUpdate(Dictionary<InstalledProgramEntry, UninstallRowViewModel> byEntry, UninstallEntryUpdate update)
    {
        if (!byEntry.TryGetValue(update.Entry, out var row))
            return;

        if (update.State == UninstallEntryState.Done && update.Result is { } result)
            ApplyResult(row, result);
        else
            row.State = update.State == UninstallEntryState.Running ? UninstallRowState.Running : UninstallRowState.Waiting;
    }

    private static void ApplyResult(UninstallRowViewModel row, UninstallEntryResult result)
    {
        row.Reason = result.Outcome == UninstallOutcome.Failed ? result.Reason : null;
        row.WasRefused = result.Outcome == UninstallOutcome.Failed && result.Refused;
        row.ResultDetail = result.Outcome == UninstallOutcome.Failed ? result.Detail : null;
        row.State = result.Outcome switch
        {
            UninstallOutcome.Removed => UninstallRowState.Removed,
            UninstallOutcome.NeedsRestart => UninstallRowState.NeedsRestart,
            UninstallOutcome.NotStarted => UninstallRowState.NotStarted,
            _ => UninstallRowState.Failed,
        };
    }

    /// <summary>Stops the run: the removals already going finish, no further one starts. Before the first removal (the restore point is being made) the run ends without removing anything.</summary>
    [RelayCommand]
    private void Stop()
    {
        if (_runner is null || IsStopping)
            return;

        IsStopping = true;
        if (_removalsStarted)
            _runner.Stop();
        else
            _runCts?.Cancel();
    }
}
