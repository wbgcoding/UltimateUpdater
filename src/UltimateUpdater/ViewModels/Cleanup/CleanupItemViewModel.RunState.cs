using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// What the row shows while and after a run: scan and run state, progress, freed and skipped figures.
public sealed partial class CleanupItemViewModel : ObservableObject
{
    /// <summary>Still being measured: the row shows a quiet "scanning" hint rather than "0 B".</summary>
    [ObservableProperty]
    private bool isScanning = true;

    /// <summary>Already cleaned in this run, so the row can show a tick.</summary>
    [ObservableProperty]
    private bool isDone;

    /// <summary>This target is the one being cleaned right now: its row shows a live bar.</summary>
    [ObservableProperty]
    private bool isCleaning;

    /// <summary>Picked for this run but not started yet; the row shows a turning ring so the list reads as a queue.</summary>
    [ObservableProperty]
    private bool isWaiting;

    /// <summary>Where this target stands in the run, as one quiet word beside its size. Its own state because two of the words (a run the user stopped, a target the run never reached) cannot be read off <see cref="IsWaiting"/>, <see cref="IsCleaning"/> and <see cref="IsDone"/>.</summary>
    [ObservableProperty]
    private CleanupTargetState runState;

    /// <summary>Whether the detail list is open. The first of three gates on per-entry marking: a closed list has nothing to show, so nothing is matched for it.</summary>
    [ObservableProperty]
    private bool isDetailsExpanded;

    /// <summary>Never true for <see cref="CleanupTargetState.Done"/>: its text is empty and an empty capsule would look like a stray box beside the tick.</summary>
    public bool ShowsRunState => RunState != CleanupTargetState.Idle && !string.IsNullOrEmpty(RunStateText);

    /// <summary>Colour is spent on two of the five words. Never red: red is reserved for Windows Update security severity.</summary>
    public bool RunStateIsSuccess => RunState == CleanupTargetState.Done;

    public bool RunStateIsCaution => RunState == CleanupTargetState.Stopped;

    /// <summary>A finished row already shows the green tick, so <see cref="CleanupTargetState.Done"/> returns empty before the localization lookup.</summary>
    public string RunStateText => RunState == CleanupTargetState.Done
        ? string.Empty
        : LocalizationService.Instance[RunState switch
        {
            CleanupTargetState.Waiting => "CleanupStateWaiting",
            CleanupTargetState.Running => "CleanupStateCleaning",
            CleanupTargetState.Stopped => "CleanupStateStopped",
            CleanupTargetState.Skipped => "CleanupStateSkipped",
            // Idle falls here too, but is unreachable while shown: ShowsRunState hides this text for Idle.
            _ => "CleanupStateWaiting",
        }];

    /// <summary>What this PC took for the area on earlier runs (the median of the last few); set by the window's view model from the history, null when it never finished the area.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLastDuration))]
    [NotifyPropertyChangedFor(nameof(LastDurationText))]
    private TimeSpan? lastRunTook;

    public bool ShowsLastDuration => LastRunTook is not null;

    /// <summary>"last time 3 min", under the row's description.</summary>
    public string LastDurationText => LastRunTook is { } took
        ? string.Format(LocalizationService.Instance["CleanupRowDuration"], CleanupDurationText.Format(took, floorAtMinute: false))
        : string.Empty;

    private long _runStartedTicks;

    /// <summary>How long the area took in the latest run, from "running" to "done"; null until it finished. A skipped or stopped area ended early and says nothing about its length.</summary>
    internal TimeSpan? RunDuration { get; private set; }

    partial void OnRunStateChanged(CleanupTargetState value)
    {
        switch (value)
        {
            case CleanupTargetState.Running:
                _runStartedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                RunDuration = null;
                break;
            case CleanupTargetState.Done when _runStartedTicks != 0:
                RunDuration = System.Diagnostics.Stopwatch.GetElapsedTime(_runStartedTicks);
                _runStartedTicks = 0;
                break;
            default:
                _runStartedTicks = 0;
                RunDuration = null;
                break;
        }

        OnPropertyChanged(nameof(ShowsRunState));
        OnPropertyChanged(nameof(RunStateIsSuccess));
        OnPropertyChanged(nameof(RunStateIsCaution));
        OnPropertyChanged(nameof(RunStateText));
        OnPropertyChanged(nameof(ShowsRunNote));
    }

    /// <summary>What this target is doing right now, in as much detail as it can give: the file being deleted, the repair step, the phase a Windows tool reports.</summary>
    [ObservableProperty]
    private string detailText = string.Empty;

    public bool HasDetail => DetailText.Length > 0;

    partial void OnDetailTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(ShowsRunNote));
    }

    partial void OnIsCleaningChanged(bool value) => OnPropertyChanged(nameof(ShowsRunNote));

    /// <summary>The reason a finished target freed nothing (admin rights missing, time limit), kept in <see cref="DetailText"/> after the run.</summary>
    public bool ShowsRunNote => !IsCleaning && RunState == CleanupTargetState.Skipped && HasDetail;

    /// <summary>How far this target has got, 0-100.</summary>
    [ObservableProperty]
    private double percent;

    /// <summary>How much this target has actually freed so far.</summary>
    [ObservableProperty]
    private long freedBytes;

    /// <summary>What the leftover programs row moved into the quarantine: frees nothing for 14 days, so it is shown apart from <see cref="FreedBytes"/>.</summary>
    [ObservableProperty]
    private long quarantinedBytes;

    /// <summary>What stayed behind, in use or refused: shown so the row's figures add up.</summary>
    [ObservableProperty]
    private long skippedBytes;

    /// <summary>The refused part of <see cref="SkippedBytes"/> (no access rather than in use).</summary>
    [ObservableProperty]
    private long protectedBytes;

    /// <summary>How a system file or image check ended; null for every other row.</summary>
    public RepairResult? RepairResult { get; set; }

    /// <summary>The name of the backup the row's last run made before it removed things (registry backup file, driver backup folder); null when none.</summary>
    public string? BackupReference { get; set; }

    /// <summary>The names (never paths) of the user and machine quarantine folders the leftover programs row's last run moved into; null when that lane moved nothing.</summary>
    internal string? QuarantineUserFolder { get; set; }

    internal string? QuarantineMachineFolder { get; set; }

    /// <summary>Why this row was not done in the last run; null when it was done or no reason is known. Recorded in the history.</summary>
    internal CleanupSkipReason? SkipReason { get; set; }

    /// <summary>"12,4 MB / 310 MB": what has gone of what was measured.</summary>
    public string ProgressText =>
        FreedBytes == 0 && QuarantinedBytes > 0
            ? string.Format(LocalizationService.Instance["CleanupLeftoversQuarantined"], ByteSize.Format(QuarantinedBytes))
            : SelectedEntryBytes > 0 ? $"{ByteSize.Format(FreedBytes)} / {ByteSize.Format(SelectedEntryBytes)}" : ByteSize.Format(FreedBytes);

    /// <summary>"3,2 MB in use, 1,1 MB protected": why this row freed less than it promised.</summary>
    public string SkippedText =>
        FormatSkippedShares(LocalizationService.Instance["CleanupInUse"], SkippedBytes, ProtectedBytes);

    /// <summary>Splits what stayed into its in-use and refused shares, each named only when present. Shared with the history window, which words the in-use share with its own key.</summary>
    internal static string FormatSkippedShares(string inUseFormat, long skippedBytes, long protectedBytes)
    {
        var inUse = Math.Max(0, skippedBytes - protectedBytes);
        var parts = new List<string>(2);
        if (inUse > 0)
            parts.Add(string.Format(inUseFormat, ByteSize.Format(inUse)));
        if (protectedBytes > 0)
            parts.Add(string.Format(LocalizationService.Instance["CleanupProtected"], ByteSize.Format(protectedBytes)));
        return string.Join(LabelValue.ListSeparator, parts);
    }

    public bool HasSkipped => SkippedBytes > 0;

    partial void OnSkippedBytesChanged(long value)
    {
        OnPropertyChanged(nameof(SkippedText));
        OnPropertyChanged(nameof(HasSkipped));
    }

    partial void OnProtectedBytesChanged(long value) => OnPropertyChanged(nameof(SkippedText));

    public string PercentText => PercentFormat.Format(Percent);

    partial void OnPercentChanged(double value) => OnPropertyChanged(nameof(PercentText));

    partial void OnFreedBytesChanged(long value) => OnPropertyChanged(nameof(ProgressText));

    partial void OnQuarantinedBytesChanged(long value) => OnPropertyChanged(nameof(ProgressText));
}
