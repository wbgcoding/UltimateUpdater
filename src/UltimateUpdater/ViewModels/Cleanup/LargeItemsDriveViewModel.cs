using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.LargeItems;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>Where one drive stands in the current run.</summary>
public enum LargeItemsDriveState
{
    /// <summary>Not scanned in this window session (it may still show a saved scan).</summary>
    Idle,
    Scanning,
    Done,

    /// <summary>Stopped by the user or ended by an error: the lists keep what was found, the figure is incomplete.</summary>
    Stopped,
}

/// <summary>
/// One fixed drive of the drive list: whether it is ticked for the next scan, and while it is scanned (and
/// afterwards) its progress bar: bytes seen against the space in use, plus the folder the walk is in.
/// </summary>
public sealed partial class LargeItemsDriveViewModel : ObservableObject
{
    /// <summary>The folder name under the bar is trimmed in the middle to this many characters.</summary>
    private const int FolderChars = 44;

    public LargeItemsDriveViewModel(string root, long freeBytes = -1)
    {
        Root = root;
        FreeText = freeBytes < 0
            ? string.Empty
            : string.Format(CultureInfo.CurrentUICulture, LocalizationService.Instance["LargeItemsDriveFree"], ByteSize.Format(freeBytes));
    }

    /// <summary>The drive root as the scanner takes it, for example <c>C:\</c>.</summary>
    public string Root { get; }

    /// <summary>"112 GB free", empty when unknown.</summary>
    public string FreeText { get; }

    public LocalizationService Loc => LocalizationService.Instance;

    /// <summary>Ticked for the next scan.</summary>
    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScanning))]
    [NotifyPropertyChangedFor(nameof(ShowsProgress))]
    [NotifyPropertyChangedFor(nameof(ShowsLastScan))]
    private LargeItemsDriveState state;

    /// <summary>0 to 1: the space the walk has seen against the space in use on the drive.</summary>
    [ObservableProperty]
    private double progressFraction;

    /// <summary>True while the space in use is unknown, so the bar cannot show a share.</summary>
    [ObservableProperty]
    private bool isIndeterminate;

    /// <summary>"120 GB of 400 GB".</summary>
    [ObservableProperty]
    private string progressText = string.Empty;

    /// <summary>The folder the walk is in, trimmed; empty when the drive is not running.</summary>
    [ObservableProperty]
    private string currentFolder = string.Empty;

    /// <summary>"Last scan: 3 days ago", empty when this drive has no saved or fresh scan.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLastScan))]
    private string lastScanText = string.Empty;

    public bool IsScanning => State == LargeItemsDriveState.Scanning;

    /// <summary>The bar block is on: while the drive runs and after a run in this session.</summary>
    public bool ShowsProgress => State != LargeItemsDriveState.Idle;

    /// <summary>The age line takes the bar's place while the drive has no run of its own.</summary>
    public bool ShowsLastScan => State == LargeItemsDriveState.Idle && LastScanText.Length > 0;

    internal void Begin(long usedBytes)
    {
        UsedBytes = usedBytes;
        ScannedBytes = 0;
        IsIndeterminate = usedBytes <= 0;
        ProgressFraction = 0;
        ProgressText = Describe(0);
        CurrentFolder = string.Empty;
        State = LargeItemsDriveState.Scanning;
    }

    internal long UsedBytes { get; private set; }

    /// <summary>The space the walk had seen at the last snapshot.</summary>
    internal long ScannedBytes { get; private set; }

    internal void Update(LargeItemSnapshot snapshot)
    {
        if (State != LargeItemsDriveState.Scanning)
            return;

        // Allocated sizes and the used figure are not the same measure, so a running bar never claims "done".
        ScannedBytes = snapshot.Bytes;
        ProgressFraction = UsedBytes > 0 ? Math.Clamp((double)snapshot.Bytes / UsedBytes, 0, 0.99) : 0;
        ProgressText = Describe(snapshot.Bytes);
        CurrentFolder = CleanupViewModel.TrimMiddle(snapshot.CurrentFolder, FolderChars);
    }

    internal void Finish()
    {
        ProgressFraction = 1;
        IsIndeterminate = false;
        ProgressText = Describe(ScannedBytes);
        CurrentFolder = string.Empty;
        State = LargeItemsDriveState.Done;
    }

    internal void Stop()
    {
        IsIndeterminate = false;
        CurrentFolder = string.Empty;
        State = LargeItemsDriveState.Stopped;
    }

    private string Describe(long bytes) => UsedBytes > 0
        ? string.Format(CultureInfo.CurrentUICulture, Loc["LargeItemsDriveProgress"], ByteSize.Format(bytes), ByteSize.Format(UsedBytes))
        : ByteSize.Format(bytes);
}

/// <summary>One entry of the drive filter: a drive root, or null for all drives.</summary>
public sealed record LargeItemsDriveFilter(string? Root, string Caption);

/// <summary>One entry of the minimum size filter.</summary>
public sealed record LargeItemsMinSize(long Bytes, string Caption);
