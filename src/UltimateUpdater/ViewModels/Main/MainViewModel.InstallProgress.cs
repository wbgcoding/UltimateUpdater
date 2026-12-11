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

// Install progress: the batch readouts, the elapsed-time timer and the mapping of worker status to rows.
public partial class MainViewModel
{
    /// <summary>The batch that is running, in install order.</summary>
    public ObservableCollection<UpdateRowViewModel> InstallBatch { get; } = [];

    private DispatcherTimer? _installTimer;
    private DateTimeOffset _installStartedAt;

    [ObservableProperty]
    private string installElapsedText = "0:00";

    // HandedOff is terminal, like NeedsManualWork (never Idle again) and Cancelled; leaving any of them out would pin the strip at "2 of 3" or "0 of 1" beside a full bar.
    public int InstallDoneCount => InstallBatch.Count(r => IsTerminalInstallState(r.InstallState));

    public int InstallTotalCount => InstallBatch.Count;

    // A finished row is a finished share whatever its outcome. An installing row counts as its whole download but never as finished: only a terminal state takes a share to 100, so the figure cannot read complete while a row still works.
    public double InstallOverallPercent =>
        InstallBatch.Count == 0
            ? 0
            : InstallBatch.Average(r => IsTerminalInstallState(r.InstallState)
                ? 100
                : r.Phase == InstallPhase.Installing ? 99 : Math.Min(99, r.InstallPercent));

    // No figure while nothing in the batch has a real one: the strip shows the moving bar alone.
    public string InstallOverallPercentText =>
        IsInstalling && !InstallHasRealProgress ? string.Empty : PercentFormat.Format(InstallOverallPercent);

    /// <summary>False while no running row has a real download figure; the install band then shows a wandering shine instead of a bar stuck at 0.</summary>
    public bool InstallHasRealProgress => InstallBatch.Any(r =>
        (r.HasRealProgress && r.Phase != InstallPhase.Installing) || r.InstallState == RowInstallState.Succeeded);

    public string InstallCountText =>
        string.Format(Loc["InstallProgressCount"], InstallDoneCount, InstallTotalCount);

    /// <summary>Batch-wide figures for the install strip: total size, downloaded so far and current speed, each shown only when it has a real number, so a batch that reports no bytes (a launcher hand-off) shows nothing rather than a zero. Not gated on batch size. The system drive's free space is deliberately not part of it.</summary>
    public string InstallTotalSizeText
    {
        get
        {
            var totalDownload = InstallBatch.Sum(r => r.DownloadSizeBytes ?? 0L);
            return totalDownload > 0 ? string.Format(Loc["InstallProgressTotalSize"], FormatBytes(totalDownload)) : string.Empty;
        }
    }

    public bool HasInstallTotalSize => InstallTotalSizeText.Length > 0;

    public string InstallDownloadedText
    {
        get
        {
            var downloaded = InstallBatch.Sum(r => r.BytesReceived ?? 0L);
            return downloaded > 0 ? string.Format(Loc["InstallProgressDownloaded"], FormatBytes(downloaded)) : string.Empty;
        }
    }

    public bool HasInstallDownloaded => InstallDownloadedText.Length > 0;

    public string InstallSpeedText
    {
        get
        {
            var speed = InstallBatch.Where(r => r.InstallState == RowInstallState.Running).Sum(r => r.BytesPerSecond);
            return speed > 0 ? $"{FormatBytes((long)speed)}/s" : string.Empty;
        }
    }

    public bool HasInstallSpeed => InstallSpeedText.Length > 0;

    private static string FormatBytes(long bytes) => ByteSize.Format(bytes);

    /// <summary>What the window shows at the top: the package being worked on.</summary>
    public UpdateRowViewModel? CurrentInstallRow =>
        InstallBatch.FirstOrDefault(r => r.InstallState == RowInstallState.Running)
        ?? InstallBatch.FirstOrDefault(r => r.InstallState == RowInstallState.Queued);

    public bool HasCurrentInstall => CurrentInstallRow is not null;

    /// <summary>Every row currently installing, in batch order: the strip's per-row list once more than one runs at a time. Rebuilt incrementally by <see cref="SyncRunningRows"/>; a new list every 250 ms would give the bound ItemsControl a full reset instead of a few Add/Remove notifications.</summary>
    public ObservableCollection<UpdateRowViewModel> RunningRows { get; } = [];

    public int RunningCount => RunningRows.Count;

    /// <summary>The strip's switch: single-row look while at most one row runs, the compact list once a second starts.</summary>
    public bool HasMultipleRunning => RunningCount >= 2;

    public bool ShowSingleInstallView => !HasMultipleRunning;

    public string InstallRunningCountText => string.Format(Loc["InstallRunningCount"], RunningCount);

    private void StartInstallProgress(IReadOnlyList<UpdateRowViewModel> batch)
    {
        InstallBatch.Clear();
        foreach (var row in batch)
            InstallBatch.Add(row);

        BeginInstallProgress();
    }

    /// <summary>Starts the elapsed and throughput ticker for <see cref="InstallBatch"/>.</summary>
    private void BeginInstallProgress()
    {
        _installStartedAt = DateTimeOffset.UtcNow;
        _progressThrottle.Reset();

        _installTimer ??= new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            // 250 ms: the batch figures (MB/s, elapsed) only move on this tick, and a slower one looks static next to how often per-row reports arrive.
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _installTimer.Tick -= OnInstallTimerTick;
        _installTimer.Tick += OnInstallTimerTick;
        _installTimer.Start();

        RefreshInstallProgress();
    }

    private void OnInstallTimerTick(object? sender, EventArgs e)
    {
        // Ends a finished download's pause and advances each running row's elapsed time before the figures are recomputed.
        foreach (var row in InstallBatch)
            row.Tick();

        RefreshInstallProgress();
    }

    private void RefreshInstallProgress()
    {
        var elapsed = DateTimeOffset.UtcNow - _installStartedAt;
        InstallElapsedText = elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{elapsed.Minutes}:{elapsed.Seconds:00}";

        OnPropertyChanged(nameof(InstallDoneCount));
        OnPropertyChanged(nameof(InstallTotalCount));
        OnPropertyChanged(nameof(InstallOverallPercent));
        OnPropertyChanged(nameof(InstallOverallPercentText));
        OnPropertyChanged(nameof(InstallHasRealProgress));
        OnPropertyChanged(nameof(InstallCountText));
        OnPropertyChanged(nameof(InstallTotalSizeText));
        OnPropertyChanged(nameof(HasInstallTotalSize));
        OnPropertyChanged(nameof(InstallDownloadedText));
        OnPropertyChanged(nameof(HasInstallDownloaded));
        OnPropertyChanged(nameof(InstallSpeedText));
        OnPropertyChanged(nameof(HasInstallSpeed));
        OnPropertyChanged(nameof(CurrentInstallRow));
        OnPropertyChanged(nameof(HasCurrentInstall));
        OnPropertyChanged(nameof(QueuePausedText));

        SyncQueueRows();
        SyncRunningRows();
        RefreshTrayStatus();
        AnnounceInstallProgress();
        RefreshTaskbar();
    }

    /// <summary>UI cue: fires once the batch's own retry round starts.</summary>
    private void OnSecondAttemptStarted() => _dispatcher.Invoke(() => IsSecondAttemptActive = true);

    /// <summary>How often a row's plain progress reaches the window: at most four times a second however often the tool prints. A synchronous hop per report ran above input priority and froze the other windows while several installs were chatting.</summary>
    internal static readonly TimeSpan InstallProgressFlushInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Newest not yet applied plain progress per row.</summary>
    private readonly Dictionary<string, InstallItemStatus> _pendingInstallProgress = new(StringComparer.OrdinalIgnoreCase);

    private bool _installProgressFlushScheduled;

    internal void OnInstallStatusChanged(InstallItemStatus status)
    {
        var key = $"{status.SourceId}:{status.ItemId}";
        var rounded = Math.Floor(status.Percent);

        // Only a plain mid-install tick may be dropped or delayed. A terminal result (Success or Error set, a manual handoff) and the flags a later tick must not overwrite cross at once, so a chatty tool never delays the report the user waits for.
        var isImmediate = status.IsTerminal || status.Error is not null || status.IsAwaitingRetry
            || status.RebootRequired || status.VersionUnchanged;
        var isTerminal = status.IsTerminal || status.Error is not null;

        var scheduleFlush = false;
        lock (_lastDispatchedInstallStatus)
        {
            if (!isImmediate
                && _lastDispatchedInstallStatus.TryGetValue(key, out var last)
                && last.Percent == rounded && last.Status == status.Status)
            {
                return;
            }

            if (isTerminal)
                _lastDispatchedInstallStatus.Remove(key);
            else
                _lastDispatchedInstallStatus[key] = (rounded, status.Status);

            if (isImmediate)
            {
                // Whatever waited for this row is older than this report.
                _pendingInstallProgress.Remove(key);
            }
            else
            {
                _pendingInstallProgress[key] = status;
                scheduleFlush = !_installProgressFlushScheduled;
                _installProgressFlushScheduled = true;
            }
        }

        if (!isImmediate)
        {
            if (scheduleFlush)
            {
                _ = Task.Delay(InstallProgressFlushInterval).ContinueWith(
                    _ => _dispatcher.BeginInvoke(FlushPendingInstallProgress, DispatcherPriority.Background),
                    CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }

            return;
        }

        _dispatcher.Invoke(() => ApplyInstallStatus(status, isTerminal));
    }

    /// <summary>Applies the newest plain progress of every row that reported since the last flush.</summary>
    private void FlushPendingInstallProgress()
    {
        InstallItemStatus[] batch;
        lock (_lastDispatchedInstallStatus)
        {
            batch = [.. _pendingInstallProgress.Values];
            _pendingInstallProgress.Clear();
            _installProgressFlushScheduled = false;
        }

        foreach (var status in batch)
            ApplyInstallStatus(status, isTerminal: false);
    }

    private void ApplyInstallStatus(InstallItemStatus status, bool isTerminal)
    {
        // Source included: ids are unique per source only, and chocolatey, scoop, pip and npm share package names. Children too: Steam's parent row has id "steam" and every game update is a child with its own id.
        var row = FindRow(status.SourceId, status.ItemId);
        if (row is null || IsAnswerToRemovedRow(status))
            return;

        row.ApplyInstallStatus(status);
        if (isTerminal)
            TrackPersistentFailure(row);

        // WindowsUpdateSource.Install throws this exact text only once the update's GUID is gone from a fresh search, never for a mere revision bump. The row is stale either way (in-process or from the elevated worker), so the source is rescanned instead of leaving that to the user.
        if (status.Success == false
            && string.Equals(status.SourceId, "windowsupdate", StringComparison.Ordinal)
            && status.Detail?.Contains("is no longer offered", StringComparison.Ordinal) == true)
        {
            _ = Background.Run(RescanSingleSourceAsync(status.SourceId), _logging, "rescan single source");
        }
    }
}
