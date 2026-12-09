using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One affected drive: "C:", its free space as text and in bytes.</summary>
public sealed record CleanupDriveFreeViewModel(string Caption, string FreeText, long FreeBytes)
{
    /// <summary>The root this line stands for ("C:\"), the key of the before/after comparison.</summary>
    public string Root => Caption + "\\";
}

// Free space beside the ring: read at open, after every scan and every run, and again when the ticked rows
// reach a different set of drives (never a disk query per click otherwise).
public partial class CleanupViewModel
{
    /// <summary>How many drive lines the header shows; the rest collapse into "+N more drives".</summary>
    private const int MaxDriveLines = 4;

    /// <summary>The free-space reader; tests replace it so no figure depends on the host disk.</summary>
    internal Func<string, long?> FreeBytesReader { get; set; } = CleanupDriveSpace.FreeBytes;

    /// <summary>Decides whether a root is a local fixed drive; replaced by tests.</summary>
    internal Func<string, bool> IsLocalFixedReader { get; set; } = CleanupDriveSpace.IsLocalFixed;

    /// <summary>The affected drives, the system drive first. A drive that cannot be queried is left out.</summary>
    [ObservableProperty]
    private IReadOnlyList<CleanupDriveFreeViewModel> driveFree = [];

    /// <summary>The roots <see cref="DriveFree"/> was read for; the tick handler compares against it.</summary>
    private IReadOnlyList<string> _driveRoots = [];

    partial void OnDriveFreeChanged(IReadOnlyList<CleanupDriveFreeViewModel> value)
    {
        OnPropertyChanged(nameof(HasFreeSpaceNow));
        OnPropertyChanged(nameof(FreeSpaceNowText));
        OnPropertyChanged(nameof(OtherDriveLines));
        OnPropertyChanged(nameof(HasMoreDrives));
        OnPropertyChanged(nameof(MoreDrivesText));
        RaiseRealGain();
    }

    /// <summary>The roots the current selection can change, system drive first.</summary>
    private IReadOnlyList<string> AffectedRootsNow() => CleanupDriveSpace.AffectedRoots(
        Items.Where(IsInRunScope).Select(i => i.Target),
        Items.Where(i => i.IsRecycleBin && IsInRunScope(i)).SelectMany(i => i.RecycleBinDriveRoots),
        IsLocalFixedReader);

    /// <summary>Reads the free space of every affected drive now.</summary>
    internal void RefreshDriveFree() => ReadDrives(AffectedRootsNow());

    /// <summary>Called when a tick changed: reads the disk only when the affected set is not the one already shown.</summary>
    private void RefreshDriveFreeIfSetChanged()
    {
        if (!IsChoosing || Items.Count == 0)
            return;

        var roots = AffectedRootsNow();
        if (!roots.SequenceEqual(_driveRoots, StringComparer.OrdinalIgnoreCase))
            ReadDrives(roots);
    }

    private void ReadDrives(IReadOnlyList<string> roots)
    {
        _driveRoots = roots;
        var read = new List<CleanupDriveFreeViewModel>(roots.Count);
        foreach (var root in roots)
        {
            if (FreeBytesReader(root) is { } free)
                read.Add(new CleanupDriveFreeViewModel(root.TrimEnd('\\'), ByteSize.Format(free), free));
        }

        DriveFree = read;
    }

    private string SystemRootNormalized => CleanupDriveSpace.Normalize(CleanupDriveSpace.SystemRoot()) ?? "C:\\";

    /// <summary>The system drive's entry, or null when it could not be queried.</summary>
    private CleanupDriveFreeViewModel? SystemDriveFree =>
        DriveFree.FirstOrDefault(d => string.Equals(d.Root, SystemRootNormalized, StringComparison.OrdinalIgnoreCase));

    public bool HasFreeSpaceNow => IsChoosing && SystemDriveFree is not null;

    /// <summary>"216,5 GB frei, +156,8 MB nach Bereinigung": free space now and what the selection would add. The drive is named by <see cref="DriveCaptionText"/>.</summary>
    public string FreeSpaceNowText => SystemDriveFree is { } system
        ? BuildFreeSpaceNowText(system.FreeBytes, SelectedBytes)
        : string.Empty;

    internal string BuildFreeSpaceNowText(long freeBytes, long selectedBytes) =>
        string.Format(Loc["CleanupFreeSpaceNow"], ByteSize.Format(freeBytes), ByteSize.Format(selectedBytes));

    /// <summary>One line per further affected drive ("D: 120 GB free"), at most three after the system drive.</summary>
    public IReadOnlyList<string> OtherDriveLines => DriveFree
        .Where(d => !string.Equals(d.Root, SystemRootNormalized, StringComparison.OrdinalIgnoreCase))
        .Take(MaxDriveLines - 1)
        .Select(d => string.Format(Loc["CleanupFreeSpaceDrive"], d.Caption.TrimEnd(':'), ByteSize.Format(d.FreeBytes)))
        .ToList();

    private int HiddenDriveCount => Math.Max(0, DriveFree.Count - MaxDriveLines);

    public bool HasMoreDrives => IsChoosing && HiddenDriveCount > 0;

    /// <summary>"+2 more drives" under the listed ones.</summary>
    public string MoreDrivesText => HiddenDriveCount > 0
        ? string.Format(Loc["CleanupFreeSpaceMoreDrives"], HiddenDriveCount)
        : string.Empty;

    /// <summary>The drive lines only show while choosing, like the system line.</summary>
    public bool HasOtherDrives => IsChoosing && OtherDriveLines.Count > 0;
}
