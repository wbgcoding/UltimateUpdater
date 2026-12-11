using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// Run progress and result figures: skipped and freed counters, the per-entry progress reports and the activity readout.
public partial class CleanupViewModel
{
    /// <summary>How many files were skipped: in use, or refused (<see cref="ProtectedFiles"/>).</summary>
    [ObservableProperty]
    private int skippedFiles;

    /// <summary>And how much that was: a locked temp folder can hold a lot.</summary>
    [ObservableProperty]
    private long skippedBytes;

    /// <summary>The refused part of <see cref="SkippedFiles"/>: no access, typically without admin rights.</summary>
    [ObservableProperty]
    private int protectedFiles;

    [ObservableProperty]
    private long protectedBytes;

    public bool HasSkipped => SkippedFiles > 0;

    /// <summary>Two counts, never one: a file in use and a file refused for lack of rights need different actions.</summary>
    public string SkippedText => FormatSkipped(
        SkippedFiles - ProtectedFiles, SkippedBytes - ProtectedBytes, ProtectedFiles, ProtectedBytes);

    internal static string FormatSkipped(int inUseFiles, long inUseBytes, int protectedFiles, long protectedBytes)
    {
        var loc = LocalizationService.Instance;
        var parts = new List<string>(2);
        if (inUseFiles > 0)
        {
            parts.Add(inUseBytes > 0
                ? string.Format(loc[inUseFiles == 1 ? "CleanupSkippedFilesSizeOne" : "CleanupSkippedFilesSize"], inUseFiles, ByteSize.Format(inUseBytes))
                : string.Format(loc[inUseFiles == 1 ? "CleanupSkippedFilesOne" : "CleanupSkippedFiles"], inUseFiles));
        }

        if (protectedFiles > 0)
        {
            parts.Add(protectedBytes > 0
                ? string.Format(loc[protectedFiles == 1 ? "CleanupProtectedFilesSizeOne" : "CleanupProtectedFilesSize"], protectedFiles, ByteSize.Format(protectedBytes))
                : string.Format(loc[protectedFiles == 1 ? "CleanupProtectedFilesOne" : "CleanupProtectedFiles"], protectedFiles));
        }

        return string.Join(" ", parts);
    }

    partial void OnSkippedBytesChanged(long value) => OnPropertyChanged(nameof(SkippedText));

    partial void OnProtectedFilesChanged(int value) => OnPropertyChanged(nameof(SkippedText));

    partial void OnProtectedBytesChanged(long value) => OnPropertyChanged(nameof(SkippedText));

    partial void OnPhaseChanged(CleanupPhase value)
    {
        if (value != CleanupPhase.Cleaning)
            AfterScanOrRunForCustomRows();

        OnPropertyChanged(nameof(IsChoosing));
        OnPropertyChanged(nameof(IsCleaning));
        OnPropertyChanged(nameof(CanEditDetails));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(ShowRescanButton));
        OnPropertyChanged(nameof(RingPercent));
        OnPropertyChanged(nameof(CanClean));
        OnPropertyChanged(nameof(ShowPauseButton));
        OnPropertyChanged(nameof(ShowResumeButton));
        OnPropertyChanged(nameof(HasFreeSpaceNow));
        OnPropertyChanged(nameof(ShowsEstimatedDuration));
        OnPropertyChanged(nameof(HasOtherDrives));
        OnPropertyChanged(nameof(HasMoreDrives));
        RaiseRealGain();
        OnPropertyChanged(nameof(HasLastCleanup));
        OnPropertyChanged(nameof(ShowsRunStatus));
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(StatusCaptionText));
        OnPropertyChanged(nameof(StatusHeadlineText));
        OnPropertyChanged(nameof(StatusFreedText));

        // Back to choosing: the previous run's picture makes way for the idle facts.
        if (value == CleanupPhase.Choosing)
        {
            StepItems = [];
            CurrentGroupKey = null;
            CurrentAreaPercentText = string.Empty;
        }

        // The result reads per section once the run is over, not only as one figure in the ring.
        foreach (var group in Groups)
            group.RunFinished = value == CleanupPhase.Finished;

        NotifyRescanCanExecuteChanged();
    }

    partial void OnCleanPercentChanged(double value)
    {
        OnPropertyChanged(nameof(RingPercent));
        OnPropertyChanged(nameof(CleanPercentText));
    }

    partial void OnFreedBytesChanged(long value)
    {
        // Never steps back inside a run; the run start resets it.
        _liveFreedShown = Math.Max(_liveFreedShown, value);
        OnPropertyChanged(nameof(FreedText));
        OnPropertyChanged(nameof(LiveFreedText));
        OnPropertyChanged(nameof(StatusFreedText));
    }

    private long _liveFreedShown;

    /// <summary>The small "~2.3 GB" under the percentage while a run works. It only climbs within a run.</summary>
    public string LiveFreedText => $"~{ByteSize.Format(_liveFreedShown)}";

    partial void OnSkippedFilesChanged(int value)
    {
        OnPropertyChanged(nameof(HasSkipped));
        OnPropertyChanged(nameof(SkippedText));
    }

    /// <summary>Keeps the newest report for a target, and only when there is somewhere to show it. Public like <see cref="FlushEntryProgress"/>: the run that feeds it cannot be started in a test.</summary>
    public void ReportEntryProgress(CleanupItemViewModel item, CleanupProgress report)
    {
        // RunState, not IsCleaning: a Progress callback is posted, so a late report must not put a settled row back on "running".
        if (item.RunState != CleanupTargetState.Running || !IsWindowVisible || !item.IsDetailsExpanded
            || !item.HasEntries || string.IsNullOrEmpty(report.CurrentItem))
            return;

        _pendingEntryProgress[item] = report;
    }

    /// <summary>Applies at most one report per target per tick. Public because the tick is a DispatcherTimer and view-model tests have no message pump.</summary>
    public void FlushEntryProgress()
    {
        if (_pendingEntryProgress.Count == 0)
            return;

        foreach (var (item, report) in _pendingEntryProgress)
        {
            // Re-checked here: the list can be closed or the target can finish between the report and the tick.
            if (IsWindowVisible && item.IsDetailsExpanded && item.RunState == CleanupTargetState.Running)
                item.ApplyEntryProgress(report.CurrentItem, report.FreedBytes);
        }

        _pendingEntryProgress.Clear();
    }

    /// <summary>The ring and the line beside it, recomputed from the rows. Averaging rows rather than counting targets keeps the figure steady while several run at once.</summary>
    private void RefreshRunProgress()
    {
        if (_runItems is not { Count: > 0 } items)
            return;

        TrackActivity();

        CleanPercent = Math.Min(100, items.Sum(i => i.IsDone ? 100 : i.Percent) / items.Count);

        var running = items.Where(i => i.IsCleaning).ToList();

        // With several targets running, the one that has said something is the interesting one; the others fold into a "+n".
        var primary = running.FirstOrDefault(i => i.HasDetail) ?? running.FirstOrDefault();
        CurrentItemText = primary is null
            ? string.Empty
            : running.Count > 1 ? $"{primary.Title} +{running.Count - 1}" : primary.Title;
        CurrentGroupKey = primary is null ? null : CleanupGroups.For(primary.Target);
        CurrentAreaPercentText = primary is null ? string.Empty : PercentFormat.Format(primary.Percent);
        CurrentDetailText = primary?.DetailText ?? string.Empty;

        RefreshAreaProgress();
    }

    /// <summary>How lively the run is right now, 0 to 1, from how closely progress ticks follow each other. The dialog turns it into the speed of its sweep animation.</summary>
    [ObservableProperty]
    private double activity = NeutralActivity;

    /// <summary>Where a run starts: no ticks have been compared yet, so neither fast nor stalled.</summary>
    private const double NeutralActivity = 0.5;

    private long _lastProgressTick;

    /// <summary>Folds the gap since the previous progress tick into <see cref="Activity"/>; only published once it moved far enough to be worth a frame.</summary>
    private void TrackActivity()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var previous = _lastProgressTick;
        _lastProgressTick = now;

        if (previous == 0)
            return;

        var next = SmoothActivity(Activity, (now - previous) / (double)System.Diagnostics.Stopwatch.Frequency);
        if (Math.Abs(next - Activity) > 0.02)
            Activity = next;
    }

    /// <summary>The silence after which the run's timer starts pulling <see cref="Activity"/> down.</summary>
    private const double StalledGapSeconds = 1.0;

    /// <summary>Called by the run's timer: <see cref="TrackActivity"/> only runs when a report arrives, so a quiet step (a long DISM or sfc pass) would otherwise keep the last fast reading. The gap is measured from the last report.</summary>
    internal void DecayStalledActivity(long nowTimestamp)
    {
        if (Phase != CleanupPhase.Cleaning || _lastProgressTick == 0)
            return;

        var gap = (nowTimestamp - _lastProgressTick) / (double)System.Diagnostics.Stopwatch.Frequency;
        if (gap < StalledGapSeconds)
            return;

        var next = SmoothActivity(Activity, gap);
        if (Math.Abs(next - Activity) > 0.02)
            Activity = next;
    }

    /// <summary>Exponential smoothing with the gap as the weight: a long silence weighs almost nothing against the low reading it produces, so a stalled step decays on its own. Pure and unit-tested.</summary>
    public static double SmoothActivity(double previous, double gapSeconds)
    {
        // Ticks this close together are as fast as the picture needs to get.
        const double FullSpeedGap = 0.25;

        // Roughly how long a silence takes to pull the value most of the way down.
        const double TimeConstant = 1.0;

        gapSeconds = double.IsFinite(gapSeconds) ? Math.Max(gapSeconds, 0) : 0;

        var instant = FullSpeedGap / Math.Max(gapSeconds, FullSpeedGap);
        var weight = Math.Exp(-gapSeconds / TimeConstant);

        return Math.Clamp(previous * weight + instant * (1 - weight), 0, 1);
    }

    /// <summary>The line under the current target's name: the command or file, verbatim.</summary>
    [ObservableProperty]
    private string currentDetailText = string.Empty;

    public bool HasCurrentDetail => CurrentDetailText.Length > 0;

    partial void OnCurrentDetailTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasCurrentDetail));
        OnPropertyChanged(nameof(CurrentPathText));
    }

    /// <summary>"4 von 10 erledigt": the run's own count, beside the ring while it works.</summary>
    public string DoneCountText => StepItems is { Count: > 0 } items
        ? string.Format(Loc[items.Count == 1 ? "CleanupDoneCountOne" : "CleanupDoneCount"], items.Count(i => i.IsDone), items.Count)
        : string.Empty;
}
