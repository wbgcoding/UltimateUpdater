using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// The detail list of a target: its entries, grouping, selection and the per-entry progress of a run.
public sealed partial class CleanupItemViewModel : ObservableObject
{
    public string SelectAllEntriesText => LocalizationService.Instance["CleanupEntriesSelectAll"];

    /// <summary>The label of the tile's one collapsible section.</summary>
    public string AdvancedHeaderText => LocalizationService.Instance["CleanupAdvanced"];

    /// <summary>The target's detail list: grouped rows, never one per file. Each starts checked; unchecking one adjusts <see cref="Bytes"/> and <see cref="Files"/> through <see cref="OnEntryToggled"/>, so every total above it stays correct. A range collection, since a scan can hand it thousands of entries.</summary>
    public RangeObservableCollection<CleanupEntryViewModel> Entries { get; } = [];

    /// <summary>Set while <see cref="ToggleAllEntries"/> drives every row's <c>IsSelected</c>: <see cref="OnEntryToggled"/> then skips its per-entry work so the totals adjust once at the end.</summary>
    private bool _suppressEntryToggle;

    /// <summary>False for the Disk Cleanup row: its parts are measured for information only, Windows' own cleanup still removes all of them, so no row can be left out.</summary>
    public bool EntriesSelectable => Target.Kind != CleanupKind.DiskCleanup;

    /// <summary>Tri-state for the details header checkbox: every entry ticked, none, or a mix.</summary>
    public bool? AllEntriesSelected => Entries.Count(e => e.IsSelected) switch
    {
        0 => false,
        var selected when selected == Entries.Count => true,
        _ => null,
    };

    /// <summary>Ticks every entry when fewer than all are selected, clears them all when every one already is, so one click always resolves to a definite state.</summary>
    [RelayCommand]
    private void ToggleAllEntries()
    {
        if (!EntriesSelectable)
            return;

        var turnOn = AllEntriesSelected != true;
        long deltaBytes = 0;
        int deltaFiles = 0;

        _suppressEntryToggle = true;
        try
        {
            foreach (var entry in Entries)
            {
                if (entry.IsSelected == turnOn)
                    continue;

                deltaBytes += (turnOn ? -1 : 1) * entry.Model.Bytes;
                deltaFiles += (turnOn ? -1 : 1) * entry.Model.Files;
                entry.IsSelected = turnOn;
            }
        }
        finally
        {
            _suppressEntryToggle = false;
        }

        _unselectedEntryBytes += deltaBytes;
        _unselectedEntryFiles += deltaFiles;
        RefreshEntryFiguresAndDriveNotes();
        RefreshSelectedEntryRisk();
        OnPropertyChanged(nameof(AllEntriesSelected));
        _onSelectionChanged();
    }

    /// <summary>What the detail list binds to: a live view over <see cref="Entries"/>, flat unless the target's rows come from several drives (see <see cref="GroupsByDrive"/>). It keeps tracking <see cref="Entries"/> across the wholesale replace <see cref="SetEntries"/> does on every scan.</summary>
    public ListCollectionView EntriesView { get; }

    /// <summary>Recycle bin rows are single files spread over several drives, so they group by drive.</summary>
    private bool GroupsByDrive => _recycleBinDrives.Count > 0;

    private void ApplyGrouping()
    {
        EntriesView.GroupDescriptions.Clear();
        if (GroupsByDrive)
            EntriesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanupEntryViewModel.DriveLabel)));

        ApplyDriveNotes();
    }

    /// <summary>The "and N more" line, per drive in that drive's group header, since one figure for all drives would belong to none. When rows on a drive are unticked as well, only the listed selection is cleaned and the note says so (see <see cref="CleanupService.PlanRecycleBinEmpty"/>).</summary>
    private void ApplyDriveNotes()
    {
        foreach (var entry in Entries)
            entry.GroupNoteText = string.Empty;

        if (!GroupsByDrive)
        {
            OnPropertyChanged(nameof(HasOmittedEntries));
            return;
        }

        foreach (var drive in _recycleBinDrives)
        {
            if (drive.OmittedCount <= 0)
                continue;

            var rows = Entries.Where(e => string.Equals(e.DriveLabel, drive.Label, StringComparison.Ordinal)).ToList();
            if (rows.Count == 0)
                continue;

            var key = DriveKeepsOmittedItems(drive) ? "CleanupMoreEntriesNotCleaned" : "CleanupMoreEntries";
            var note = string.Format(
                LocalizationService.Instance[key], drive.OmittedCount, ByteSize.Format(drive.OmittedBytes));

            foreach (var row in rows)
                row.GroupNoteText = note;
        }

        OnPropertyChanged(nameof(HasOmittedEntries));
    }

    public bool HasEntries => Entries.Count > 0;

    /// <summary>True when the tile has anything for its "Advanced" section: detail rows, or an age setting (the recycle bin and every temp or cache row).</summary>
    public bool HasAdvanced => HasEntries || HasMinAgeEditor || IsRecycleBin;

    public string DetailsHeaderText =>
        string.Format(LocalizationService.Instance["CleanupShowDetails"], Entries.Count);

    /// <summary>What Clean must leave untouched: every entry the user unchecked, and every one the search hides (it stays ticked, but a run only works on what is on screen). Empty means clean everything the scan found.</summary>
    public IReadOnlyCollection<string> ExcludedEntryPaths =>
        Entries.Where(e => !e.IsSelected || IsEntryHiddenByFilter(e)).Select(e => e.Model.Path).ToList();

    /// <summary>The rows the user saw and left ticked, handed to a recycle-bin clean so it deletes nothing that reached the bin after the scan, and to the old .NET versions, which remove only what was ticked. A row the search hides is not among them. Null for every other kind.</summary>
    public IReadOnlyCollection<string>? ConfirmedEntryPathsForRun =>
        Target.Kind is CleanupKind.RecycleBin or CleanupKind.OldDotnetVersions
            ? Entries.Where(e => e.IsSelected && !IsEntryHiddenByFilter(e)).Select(e => e.Model.Path).ToList()
            : null;

    /// <summary>The row the last applied report landed on, so the next one can retire it.</summary>
    private CleanupEntryViewModel? _runningEntry;

    /// <summary>What the target had freed when that row became current, and at the last report applied: a report has no per-row verdict, and the growth of this figure is the only sign that anything went.</summary>
    private long _freedWhenEntryStarted;
    private long _freedAtLastReport;

    /// <summary>Every row back to the start of a run. A row the user unticked, or the search hides, is settled before the run begins, since it goes to Clean as an exclusion.</summary>
    public void ResetEntryStates()
    {
        _runningEntry = null;
        _freedWhenEntryStarted = 0;
        _freedAtLastReport = 0;

        foreach (var entry in Entries)
        {
            entry.State = entry.IsSelected && !IsEntryHiddenByFilter(entry) ? EntryState.Pending : EntryState.Skipped;
            entry.FreedBytes = 0;
        }
    }

    /// <summary>Marks the row one progress report belongs to. The recycle bin reports each file's original path, so its rows match exactly (their own path is the transient <c>$R</c> file, which no report names). Every other target reports a file inside a grouped folder, so the row with the longest matching prefix wins. This is the first of three gates: a closed detail list matches nothing; the caller adds the other two (dialog on screen, at most one report per 200 ms).</summary>
    public void ApplyEntryProgress(string currentPath, long freedSoFar)
    {
        if (!IsDetailsExpanded || Entries.Count == 0 || string.IsNullOrEmpty(currentPath))
            return;

        var match = MatchEntry(currentPath, out var exact);
        var freedSinceLastReport = freedSoFar - _freedAtLastReport;
        _freedAtLastReport = freedSoFar;

        if (match is null || match.State is EntryState.Skipped || ReferenceEquals(match, _runningEntry))
            return;

        // The one per-row verdict a report carries. The recycle bin reports once per item and its freed figure grows only for an item actually removed, so no growth means this item stayed behind, even when the 200 ms gate dropped reports in between. A prefix match cannot say the same: it reports every tenth file, and a folder of empty files frees nothing.
        if (exact && freedSinceLastReport <= 0 && match.Model.Bytes > 0)
        {
            FinishRunningEntry(EntryState.Cleaned, freedSoFar);
            match.State = EntryState.Skipped;
            return;
        }

        // A different row is being worked on, so the previous one is done.
        FinishRunningEntry(EntryState.Cleaned, freedSoFar);

        match.State = EntryState.Running;
        _runningEntry = match;
        _freedWhenEntryStarted = freedSoFar;
    }

    /// <summary>The target is finished, so no row may still read "running". Unticked rows, and every row of a stopped or unfinished target, are still on disk and say so. For a target that ran to the end, leftovers read as cleaned; what stayed behind in use is only known for the whole target (<see cref="SkippedText"/>). Those rows share what the target freed beyond what the reports credited, in list order and each capped at its own size.</summary>
    public void ResolveEntryStates(bool completed)
    {
        FinishRunningEntry(completed ? EntryState.Cleaned : EntryState.Skipped, _freedAtLastReport);

        var uncredited = Math.Max(0, FreedBytes + QuarantinedBytes - Entries.Sum(e => e.FreedBytes));

        foreach (var entry in Entries)
        {
            if (entry.State is EntryState.Cleaned or EntryState.Skipped)
                continue;

            var cleaned = completed && entry.IsSelected;
            entry.State = cleaned ? EntryState.Cleaned : EntryState.Skipped;
            var credit = cleaned ? Math.Min(uncredited, entry.Model.Bytes) : 0;
            entry.FreedBytes = credit;
            uncredited -= credit;
        }
    }

    private void FinishRunningEntry(EntryState state, long freedSoFar)
    {
        if (_runningEntry is not { } entry)
            return;

        // Capped at the measured size: the boundary between two rows is only as sharp as the reports are frequent, and a row must not be credited with its neighbour's bytes.
        entry.FreedBytes = state == EntryState.Cleaned
            ? Math.Clamp(freedSoFar - _freedWhenEntryStarted, 0, entry.Model.Bytes)
            : 0;
        entry.State = state;
        _runningEntry = null;
    }

    private CleanupEntryViewModel? MatchEntry(string currentPath, out bool exact)
    {
        exact = false;
        CleanupEntryViewModel? best = null;
        var bestLength = 0;

        foreach (var entry in Entries)
        {
            if (entry.Model.OriginalPath is { Length: > 0 } original)
            {
                if (string.Equals(original, currentPath, StringComparison.OrdinalIgnoreCase))
                {
                    exact = true;
                    return entry;
                }

                continue;
            }

            var path = entry.Model.Path;
            if (path.Length > bestLength && IsUnder(currentPath, path))
            {
                best = entry;
                bestLength = path.Length;
            }
        }

        return best;
    }

    /// <summary>Prefix on whole path SEGMENTS: "…\Temp" must never claim a file in "…\Temp2".</summary>
    private static bool IsUnder(string path, string folder)
    {
        if (folder.Length == 0 || !path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            return false;

        return path.Length == folder.Length
            || folder[^1] is '\\' or '/'
            || path[folder.Length] is '\\' or '/';
    }

    private int _omittedEntryCount;
    private long _omittedEntryBytes;
    private IReadOnlyList<RecycleBinDriveSummary> _recycleBinDrives = [];

    /// <summary>The drive roots the last recycle-bin scan found a bin on; empty for every other row.</summary>
    internal IEnumerable<string> RecycleBinDriveRoots => _recycleBinDrives.Select(d => d.Root);

    /// <summary>The line under the whole list, suppressed while every drive states its own share in its group header.</summary>
    public bool HasOmittedEntries => _omittedEntryCount > 0 && !GroupsByDrive;

    public string OmittedEntriesText => string.Format(
        LocalizationService.Instance["CleanupMoreEntries"], _omittedEntryCount, ByteSize.Format(_omittedEntryBytes));

    /// <summary>Replaces the detail list from a fresh scan; every entry starts checked and sums to the target's scanned total. <paramref name="recycleBinDrives"/> comes with a recycle-bin scan only: each drive's label for the grouping and what it left out of the list.</summary>
    public void SetEntries(
        IEnumerable<CleanupEntry>? entries, int omittedCount = 0, long omittedBytes = 0,
        IReadOnlyList<RecycleBinDriveSummary>? recycleBinDrives = null)
    {
        Entries.Clear();
        _unselectedEntryBytes = 0;
        _unselectedEntryFiles = 0;
        RaiseSelectedEntryFigures();
        _omittedEntryCount = omittedCount;
        _omittedEntryBytes = omittedBytes;
        _recycleBinDrives = recycleBinDrives ?? [];

        if (entries is not null)
        {
            // Built as a plain list and added in one go: one notification for the whole scan.
            Entries.AddRange(entries
                .Select(entry => new CleanupEntryViewModel(
                    entry, OnEntryToggled, OnEntryPermanentlyExcluded, Target.RiskLevel, () => ConsequenceText,
                    readOnly: !EntriesSelectable)
                {
                    DriveLabel = DriveLabelFor(entry),
                })
                .ToList());

            // An installation is removed only when the user ticks it: the rows start unticked, and the figures follow.
            if (Target.Kind == CleanupKind.OldDotnetVersions)
            {
                _suppressEntryToggle = true;
                try
                {
                    foreach (var row in Entries)
                        row.IsSelected = false;
                }
                finally
                {
                    _suppressEntryToggle = false;
                }

                _unselectedEntryBytes = Entries.Sum(e => e.Model.Bytes);
                _unselectedEntryFiles = Entries.Sum(e => e.Model.Files);
                RaiseSelectedEntryFigures();
            }
        }

        ApplyGrouping();
        RefreshSelectedEntryRisk();
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(HasAdvanced));
        OnPropertyChanged(nameof(HasUnknownSize));
        RaiseSizeCell();
        OnPropertyChanged(nameof(DetailsHeaderText));
        OnPropertyChanged(nameof(HasOmittedEntries));
        OnPropertyChanged(nameof(OmittedEntriesText));
        OnPropertyChanged(nameof(AllEntriesSelected));
    }

    /// <summary>The drive group a row belongs to, named as the scan saw the drive. A row whose root matches no summary keeps its own root.</summary>
    private string DriveLabelFor(CleanupEntry entry)
    {
        var root = System.IO.Path.GetPathRoot(entry.Path);
        if (string.IsNullOrEmpty(root))
            return string.Empty;

        foreach (var drive in _recycleBinDrives)
        {
            if (string.Equals(drive.Root, root, StringComparison.OrdinalIgnoreCase))
                return drive.Label;
        }

        return root;
    }

    /// <summary>Keeps the selected figures in step with the entry ticks; the found figures are not touched.</summary>
    private void OnEntryToggled(CleanupEntryViewModel entry)
    {
        if (_suppressEntryToggle)
            return;

        var sign = entry.IsSelected ? -1 : 1;
        _unselectedEntryBytes += sign * entry.Model.Bytes;
        _unselectedEntryFiles += sign * entry.Model.Files;

        // The figure and the drive's own note both depend on whether anything on that drive is unticked.
        RefreshEntryFiguresAndDriveNotes();
        RefreshSelectedEntryRisk();
        OnPropertyChanged(nameof(AllEntriesSelected));
        _onSelectionChanged();
    }
}
