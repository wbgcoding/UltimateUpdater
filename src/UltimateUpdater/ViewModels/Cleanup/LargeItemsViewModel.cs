using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.LargeItems;
using UltimateUpdater.Services.Formatting;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One entry of the list: a file or a folder with its size, its last change and whether it may be removed here.</summary>
public sealed class LargeItemRowViewModel
{
    /// <summary>The path is shown in the list trimmed in the middle to this many characters.</summary>
    private const int PathChars = 96;

    internal LargeItemRowViewModel(LargeItem item, bool isFolder, LargeItemsViewModel owner)
    {
        Path = item.Path;
        Bytes = item.Bytes;
        IsFolder = isFolder;
        IsProtected = item.IsProtected;
        Owner = owner;
        DisplayPath = CleanupViewModel.TrimMiddle(item.Path, PathChars);
        SizeText = ByteSize.Format(item.Bytes);
        ChangedText = item.LastWrite == DateTime.MinValue
            ? "-"
            : item.LastWrite.ToString("d", CultureInfo.CurrentCulture);
        DriveRoot = System.IO.Path.GetPathRoot(item.Path) ?? string.Empty;
        Name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(item.Path));
    }

    public string Path { get; }

    /// <summary>The last part of the path: the file or folder name the name filter looks at first.</summary>
    public string Name { get; }

    /// <summary>The drive the item sits on (<c>D:\</c>), for the drive filter.</summary>
    public string DriveRoot { get; }

    public long Bytes { get; }

    public bool IsFolder { get; }

    /// <summary>True for an item that can be looked at but never removed here.</summary>
    public bool IsProtected { get; }

    /// <summary>False for a protected item: its delete entries are hidden and their commands cannot run.</summary>
    public bool CanDelete => !IsProtected;

    public string DisplayPath { get; }

    public string SizeText { get; }

    public string ChangedText { get; }

    /// <summary>The list's view model, so the context menu of a row can reach the commands.</summary>
    public LargeItemsViewModel Owner { get; }
}

/// <summary>
/// The storage usage window: scans the ticked drives in parallel for their largest files and folders, fills the
/// lists while the scans run, filters them by name, drive and size, and lets the user look at what it found, open
/// it in Explorer, copy the path and, for what is not protected, move it to the recycle bin or delete it. The last
/// finished scan of each drive is kept and shown on the next open. Everything that touches the disk or the screen
/// sits behind a seam so tests drive it without.
/// </summary>
public sealed partial class LargeItemsViewModel : ObservableObject
{
    /// <summary>How many files and how many folders each drive contributes.</summary>
    internal const int TopCount = 100;

    /// <summary>The only timer of a run: how often the running scans are asked for a snapshot.</summary>
    internal static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromMilliseconds(300);

    private static readonly long[] MinSizeSteps =
        [0, 100L * 1024 * 1024, 500L * 1024 * 1024, 1024L * 1024 * 1024, 5L * 1024 * 1024 * 1024, 10L * 1024 * 1024 * 1024];

    private readonly LoggingService _logging;
    private readonly Dictionary<string, LargeItemReport> _driveReports = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _savedAt = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<(string Path, long Bytes, bool IsFolder), LargeItemRowViewModel> _rowCache = [];
    private List<LargeItemRowViewModel> _allFiles = [];
    private List<LargeItemRowViewModel> _allFolders = [];
    private CancellationTokenSource? _scan;

    public LargeItemsViewModel(LoggingService logging, IReadOnlyList<LargeItemsDriveViewModel>? drives = null)
    {
        _logging = logging;
        Drives = drives ?? ReadDrives();
        if (drives is null)
        {
            var system = Drives.FirstOrDefault(d => string.Equals(d.Root, CleanupDriveSpace.SystemRoot(), StringComparison.OrdinalIgnoreCase))
                         ?? Drives.FirstOrDefault();
            if (system is not null)
                system.IsSelected = true;
        }

        foreach (var drive in Drives)
            drive.PropertyChanged += OnDrivePropertyChanged;

        MinSizes = MinSizeSteps
            .Select(step => new LargeItemsMinSize(
                step,
                step == 0
                    ? Loc["LargeItemsAnySize"]
                    : string.Format(CultureInfo.CurrentUICulture, Loc["LargeItemsMinSizeOption"], ByteSize.Format(step))))
            .ToList();
        selectedMinSize = MinSizes[0];
        DriveFilters.Add(new LargeItemsDriveFilter(null, Loc["LargeItemsAllDrives"]));
        selectedDriveFilter = DriveFilters[0];
        UpdateState();
    }

    public LocalizationService Loc => LocalizationService.Instance;

    /// <summary>The fixed drives that are ready, the system drive first.</summary>
    public IReadOnlyList<LargeItemsDriveViewModel> Drives { get; }

    /// <summary>The rows the open list shows: what survives the filters, biggest first. Updated in place, so a
    /// selection and the scroll position survive the live refresh.</summary>
    public ObservableCollection<LargeItemRowViewModel> Files { get; } = [];

    public ObservableCollection<LargeItemRowViewModel> Folders { get; } = [];

    /// <summary>"All drives" and every drive that has rows.</summary>
    public ObservableCollection<LargeItemsDriveFilter> DriveFilters { get; } = [];

    public IReadOnlyList<LargeItemsMinSize> MinSizes { get; }

    /// <summary>The drive filter is only worth showing once rows of two drives exist.</summary>
    public bool ShowsDriveFilter => DriveFilters.Count > 2;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    [NotifyCanExecuteChangedFor(nameof(RecycleCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isScanning;

    /// <summary>No scan runs: the drive boxes and the Scan button can be used.</summary>
    public bool IsIdle => !IsScanning;

    /// <summary>"Scanning C:\, D:\…" while the scans run, empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string scanText = string.Empty;

    /// <summary>"3 folders could not be read…" after a scan that missed some, empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string unreadableText = string.Empty;

    /// <summary>What the last remove ended in when it did not simply work (access denied, in use). Empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string messageText = string.Empty;

    /// <summary>"Stopped. The lists show what was found so far." after a Stop, empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string stoppedText = string.Empty;

    /// <summary>"Results of the last scan (3 days ago)…" while the lists show saved results, empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string lastRunText = string.Empty;

    /// <summary>"12 of 100 shown" while a filter hides rows of the open list, empty otherwise.</summary>
    [ObservableProperty]
    private string countText = string.Empty;

    /// <summary>True once a scan finished or saved results were loaded, so an empty list reads as "nothing found"
    /// rather than "not scanned".</summary>
    [ObservableProperty]
    private bool hasScanned;

    /// <summary>The name filter (fuzzy, on the file or folder name; a plain part of the path matches too).</summary>
    [ObservableProperty]
    private string filterText = string.Empty;

    [ObservableProperty]
    private LargeItemsDriveFilter selectedDriveFilter;

    [ObservableProperty]
    private LargeItemsMinSize selectedMinSize;

    /// <summary>True while the Folders tab is open (the empty hint and the count belong to the open list).</summary>
    [ObservableProperty]
    private bool showFolders;

    /// <summary>What an empty open list says; empty while it has rows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsEmpty))]
    private string emptyText = string.Empty;

    public bool ShowsEmpty => EmptyText.Length > 0;

    public bool HasStatus => ScanText.Length > 0 || UnreadableText.Length > 0 || MessageText.Length > 0
        || StoppedText.Length > 0 || LastRunText.Length > 0;

    // Seams, replaced by tests.

    /// <summary>Starts the scan of one drive root; the handle is polled for snapshots and awaited for the end.</summary>
    internal Func<string, CancellationToken, LargeItemScan> Starter { get; set; } =
        (root, ct) => LargeItemScanner.Start(root, TopCount, LargeItemScanner.DefaultParallelism, ct);

    /// <summary>How often the running scans are looked at; tests shorten it.</summary>
    internal TimeSpan RefreshInterval { get; set; } = DefaultRefreshInterval;

    /// <summary>The saved last scans; null (tests) neither loads nor saves.</summary>
    internal LargeItemsStore? Store { get; set; }

    /// <summary>The protection rule applied to a saved item when it is loaded again.</summary>
    internal Func<string, bool, bool> IsProtected { get; set; } = LargeItemProtection.IsProtected;

    /// <summary>Whether a saved item is still on the disk (a gone one is left out of the loaded list).</summary>
    internal Func<string, bool, bool> Exists { get; set; } = (path, isFolder) => isFolder ? Directory.Exists(path) : File.Exists(path);

    internal Func<DateTime> Now { get; set; } = () => DateTime.Now;

    internal Func<string, bool, CancellationToken, LargeItemActionOutcome> Recycler { get; set; } = (_, _, _) =>
        new(LargeItemActionResult.Refused, 0);

    internal Func<string, bool, LargeItemActionOutcome> Deleter { get; set; } = (_, _) =>
        new(LargeItemActionResult.Refused, 0);

    /// <summary>Asks the confirm question (headline); the real one shows the app's dialog.</summary>
    internal Func<string, bool, bool> Confirm { get; set; } = (headline, destructive) =>
        Dialogs.Confirm(headline, string.Empty, destructive: destructive);

    internal Action<string> OpenInExplorer { get; set; } = LaunchExplorerSelecting;

    internal Action<string> SetClipboardText { get; set; } = text => System.Windows.Clipboard.SetText(text);

    /// <summary>Wires the real removal and the saved scans for the window; tests set their own.</summary>
    internal void UseRealActions()
    {
        Recycler = (path, isFolder, ct) => LargeItemDeleter.Recycle(path, isFolder, _logging, ct);
        Deleter = (path, isFolder) => LargeItemDeleter.Delete(path, isFolder, _logging);
        Store = new LargeItemsStore(_logging);
    }

    private static IReadOnlyList<LargeItemsDriveViewModel> ReadDrives()
    {
        var systemRoot = CleanupDriveSpace.SystemRoot();
        var list = new List<LargeItemsDriveViewModel>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives()
                         .Where(d => d.DriveType == DriveType.Fixed)
                         .OrderBy(d => string.Equals(d.Name, systemRoot, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                         .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!drive.IsReady)
                        continue;

                    list.Add(new(drive.Name, drive.AvailableFreeSpace));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // a drive that cannot be queried is left out
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // no drive list at all: the list stays empty and Scan stays off
        }

        return list;
    }

    private void OnDrivePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LargeItemsDriveViewModel.IsSelected))
            ScanCommand.NotifyCanExecuteChanged();
    }

    private bool CanScan() => !IsScanning && Drives.Any(d => d.IsSelected);

    // The scan.

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        var drives = Drives.Where(d => d.IsSelected).ToList();
        if (drives.Count == 0)
            return;

        using var cts = new CancellationTokenSource();
        _scan = cts;
        IsScanning = true;
        MessageText = string.Empty;
        UnreadableText = string.Empty;
        StoppedText = string.Empty;
        ScanText = string.Format(
            CultureInfo.CurrentUICulture, Loc["LargeItemsScanning"], string.Join(", ", drives.Select(d => d.Root)));

        // Only the drives about to be scanned lose their rows; another drive keeps its saved result.
        foreach (var drive in drives)
        {
            _driveReports.Remove(drive.Root);
            _savedAt.Remove(drive.Root);
            drive.LastScanText = string.Empty;
        }

        RebuildLists();

        var scans = new List<LargeItemScan>();
        try
        {
            foreach (var drive in drives)
            {
                var scan = Starter(drive.Root, cts.Token);
                drive.Begin(scan.UsedBytes);
                scans.Add(scan);
            }

            var observed = scans.Select((scan, i) => ObserveAsync(drives[i], scan, cts.Token)).ToArray();
            var all = Task.WhenAll(observed);

            // One loop, one timer: ask every running scan for its snapshot off the screen thread, merge, repeat.
            while (true)
            {
                var winner = await Task.WhenAny(all, Task.Delay(RefreshInterval));
                var snapshots = await Task.Run(() => scans.Select(s => s.Snapshot()).ToArray());
                for (var i = 0; i < drives.Count; i++)
                {
                    drives[i].Update(snapshots[i]);
                    _driveReports[drives[i].Root] = snapshots[i].Report;
                }

                RebuildLists();
                if (winner == all)
                    break;
            }

            await FinishAsync(drives, observed.Select(t => t.Result).ToArray());
        }
        finally
        {
            ScanText = string.Empty;
            IsScanning = false;
            _scan = null;
            UpdateLastRunText();
            UpdateState();
        }
    }

    /// <summary>Waits for one drive's scan: its report, or null when it was stopped or could not be finished.</summary>
    private async Task<LargeItemReport?> ObserveAsync(LargeItemsDriveViewModel drive, LargeItemScan scan, CancellationToken stop)
    {
        try
        {
            return await scan.Completion.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.Warn($"Storage usage: scan of '{drive.Root}' failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Takes the end of a run in: a finished drive shows its full report and is saved, a stopped one keeps
    /// the partial lists and is not saved.</summary>
    private async Task FinishAsync(IReadOnlyList<LargeItemsDriveViewModel> drives, LargeItemReport?[] reports)
    {
        var now = Now();
        var finished = new List<(string Root, LargeItemReport Report)>();
        for (var i = 0; i < drives.Count; i++)
        {
            if (reports[i] is { } report)
            {
                _driveReports[drives[i].Root] = report;
                drives[i].Finish();
                drives[i].LastScanText = LastScanLabel(now, now);
                finished.Add((drives[i].Root, report));
            }
            else
            {
                drives[i].Stop();
            }
        }

        RebuildLists();
        UnreadableText = UnreadableCount() is var missed and > 0
            ? string.Format(CultureInfo.CurrentUICulture, Loc["LargeItemsUnreadable"], missed)
            : string.Empty;
        StoppedText = drives.Any(d => d.State == LargeItemsDriveState.Stopped) ? Loc["LargeItemsStopped"] : string.Empty;
        HasScanned = true;

        if (Store is { } store && finished.Count > 0)
        {
            var at = new DateTimeOffset(now);
            await Task.Run(() =>
            {
                foreach (var (root, report) in finished)
                    store.Save(root, StoredDriveScan.From(report, at));
            });
        }
    }

    private int UnreadableCount() => _driveReports.Values.Sum(r => r.Unreadable);

    [RelayCommand(CanExecute = nameof(IsScanning))]
    private void Stop() => _scan?.Cancel();

    /// <summary>Ends a running scan; the window calls it on close.</summary>
    internal void CancelScan() => _scan?.Cancel();

    // The saved last scans.

    /// <summary>Shows the saved scan of every drive that has one, with its age. Does nothing without a store or
    /// while a scan runs; an item that is gone from the disk is left out and every item is judged afresh for
    /// protection.</summary>
    public async Task LoadLastAsync()
    {
        if (Store is not { } store || IsScanning)
            return;

        var saved = await Task.Run(() => store.Load());
        if (IsScanning || saved.Count == 0)
            return;

        var roots = Drives.Select(d => d.Root).Where(saved.ContainsKey).ToList();
        var loaded = await Task.Run(() => roots.ToDictionary(
            root => root,
            root => ToReport(saved[root]),
            StringComparer.OrdinalIgnoreCase));
        if (IsScanning)
            return;

        var now = Now();
        foreach (var root in roots)
        {
            if (_driveReports.ContainsKey(root))
                continue;

            var drive = Drives.First(d => string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase));
            _driveReports[root] = loaded[root];
            _savedAt[root] = saved[root].ScannedAt;
            drive.LastScanText = LastScanLabel(saved[root].ScannedAt.LocalDateTime, now);
        }

        if (_savedAt.Count > 0)
            HasScanned = true;

        RebuildLists();
        UpdateLastRunText();
    }

    private LargeItemReport ToReport(StoredDriveScan scan) => new(
        scan.Files.Where(i => Exists(i.Path, false)).Select(i => ToItem(i, false)).ToList(),
        scan.Folders.Where(i => Exists(i.Path, true)).Select(i => ToItem(i, true)).ToList(),
        scan.Unreadable);

    private LargeItem ToItem(StoredLargeItem item, bool isFolder) =>
        new(item.Path, item.Bytes, item.LastWrite, IsProtected(item.Path, isFolder));

    private string LastScanLabel(DateTime at, DateTime now) => string.Format(
        CultureInfo.CurrentUICulture, Loc["LargeItemsLastScan"], CleanupItemViewModel.RelativeDay(at, now));

    private void UpdateLastRunText()
    {
        if (IsScanning || _savedAt.Count == 0)
        {
            LastRunText = string.Empty;
            return;
        }

        var oldest = _savedAt.Values.Min().LocalDateTime;
        LastRunText = string.Format(
            CultureInfo.CurrentUICulture, Loc["LargeItemsLastRun"], CleanupItemViewModel.RelativeDay(oldest, Now()));
    }

    // The lists and their filters.

    partial void OnFilterTextChanged(string value) => ApplyFilters();

    partial void OnSelectedDriveFilterChanged(LargeItemsDriveFilter value) => ApplyFilters();

    partial void OnSelectedMinSizeChanged(LargeItemsMinSize value) => ApplyFilters();

    partial void OnShowFoldersChanged(bool value) => UpdateState();

    partial void OnIsScanningChanged(bool value) => UpdateState();

    partial void OnHasScannedChanged(bool value) => UpdateState();

    /// <summary>Test and review seam: shows a report as if a scan had found it (rows of each drive under its root).</summary>
    internal void ShowReport(LargeItemReport report)
    {
        var roots = report.Files.Concat(report.Folders)
            .Select(i => Path.GetPathRoot(i.Path) ?? string.Empty).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            bool Here(LargeItem item) => string.Equals(Path.GetPathRoot(item.Path), root, StringComparison.OrdinalIgnoreCase);
            _driveReports[root] = new LargeItemReport(
                report.Files.Where(Here).ToList(), report.Folders.Where(Here).ToList(), report.Unreadable);
        }

        HasScanned = true;
        RebuildLists();
    }

    /// <summary>Rebuilds both lists from the per-drive reports: rows are reused where path and size are the same,
    /// everything is sorted biggest first and the filters applied.</summary>
    private void RebuildLists()
    {
        var cache = new Dictionary<(string, long, bool), LargeItemRowViewModel>();
        List<LargeItemRowViewModel> Rows(IEnumerable<LargeItem> items, bool isFolder) => items
            .OrderByDescending(i => i.Bytes).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .Select(item =>
            {
                var key = (item.Path, item.Bytes, isFolder);
                if (!_rowCache.TryGetValue(key, out var row) || row.IsProtected != item.IsProtected)
                    row = new LargeItemRowViewModel(item, isFolder, this);
                cache[key] = row;
                return row;
            }).ToList();

        _allFiles = Rows(_driveReports.Values.SelectMany(r => r.Files), false);
        _allFolders = Rows(_driveReports.Values.SelectMany(r => r.Folders), true);
        _rowCache = cache;
        RefreshDriveFilters();
        ApplyFilters();
    }

    private void RefreshDriveFilters()
    {
        var roots = _allFiles.Concat(_allFolders).Select(r => r.DriveRoot).Where(r => r.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        var wanted = new List<LargeItemsDriveFilter> { new(null, Loc["LargeItemsAllDrives"]) };
        wanted.AddRange(roots.Select(r => new LargeItemsDriveFilter(r, r)));

        var selectedRoot = SelectedDriveFilter?.Root;
        SyncCollection(DriveFilters, wanted);
        var keep = DriveFilters.FirstOrDefault(f => string.Equals(f.Root, selectedRoot, StringComparison.OrdinalIgnoreCase))
                   ?? DriveFilters[0];
        if (!Equals(SelectedDriveFilter, keep))
            SelectedDriveFilter = keep;

        OnPropertyChanged(nameof(ShowsDriveFilter));
    }

    private void ApplyFilters()
    {
        SyncCollection(Files, _allFiles.Where(Passes).ToList());
        SyncCollection(Folders, _allFolders.Where(Passes).ToList());
        UpdateState();
    }

    private bool Passes(LargeItemRowViewModel row)
    {
        if (SelectedMinSize is { Bytes: > 0 } min && row.Bytes < min.Bytes)
            return false;

        if (SelectedDriveFilter is { Root: { } root } && !string.Equals(row.DriveRoot, root, StringComparison.OrdinalIgnoreCase))
            return false;

        var query = FilterText.Trim();
        return query.Length == 0
               || UpdateFilter.MatchesQuery(query, row.Name, string.Empty)
               || row.Path.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsFiltered => SelectedMinSize.Bytes > 0 || SelectedDriveFilter.Root is not null || FilterText.Trim().Length > 0;

    /// <summary>The empty hint and the "N of M" count of the open list.</summary>
    private void UpdateState()
    {
        var shown = ShowFolders ? Folders.Count : Files.Count;
        var total = ShowFolders ? _allFolders.Count : _allFiles.Count;

        CountText = IsFiltered && total > 0 && shown < total
            ? string.Format(CultureInfo.CurrentUICulture, Loc["LargeItemsShown"], shown, total)
            : string.Empty;

        EmptyText = shown > 0 ? string.Empty
            : total > 0 ? Loc["LargeItemsEmptyFiltered"]
            : IsScanning ? Loc["LargeItemsEmptyScanning"]
            : HasScanned ? Loc["LargeItemsEmptyNone"]
            : Loc["LargeItemsEmptyIdle"];
    }

    /// <summary>Makes <paramref name="target"/> equal to <paramref name="wanted"/> with the fewest changes, so
    /// the rows that stay keep their selection and the list does not jump.</summary>
    private static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> wanted)
    {
        var keep = new HashSet<T>(wanted);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i]))
                target.RemoveAt(i);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < target.Count && EqualityComparer<T>.Default.Equals(target[i], wanted[i]))
                continue;

            var at = target.IndexOf(wanted[i]);
            if (at >= 0)
                target.Move(at, i);
            else
                target.Insert(i, wanted[i]);
        }
    }

    // Row actions.

    [RelayCommand]
    private void OpenFolder(LargeItemRowViewModel? row)
    {
        if (row is null)
            return;

        try
        {
            OpenInExplorer(row.Path);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _logging.Warn($"Large items: Explorer could not be opened for '{row.Path}': {ex.Message}");
        }
    }

    [RelayCommand]
    private void CopyPath(LargeItemRowViewModel? row)
    {
        if (row is null)
            return;

        try
        {
            SetClipboardText(row.Path);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _logging.Warn($"Large items: the path could not be copied: {ex.Message}");
        }
    }

    private bool CanRemove(LargeItemRowViewModel? row) => row is { CanDelete: true } && !IsScanning;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RecycleAsync(LargeItemRowViewModel? row)
    {
        if (!CanRemove(row))
            return;

        var question = string.Format(CultureInfo.CurrentUICulture, Loc["LargeItemsRecycleConfirm"], row!.Path, row.SizeText);
        if (!Confirm(question, false))
            return;

        var ct = CancellationToken.None;
        var outcome = await Task.Run(() => Recycler(row.Path, row.IsFolder, ct));
        Apply(row, outcome);
    }

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task DeleteAsync(LargeItemRowViewModel? row)
    {
        if (!CanRemove(row))
            return;

        var question = string.Format(CultureInfo.CurrentUICulture, Loc["LargeItemsDeleteConfirm"], row!.Path, row.SizeText);
        if (!Confirm(question, true))
            return;

        var outcome = await Task.Run(() => Deleter(row.Path, row.IsFolder));
        Apply(row, outcome);
    }

    /// <summary>Takes a finished removal into the list: a gone item leaves it, a failure says why.</summary>
    private void Apply(LargeItemRowViewModel row, LargeItemActionOutcome outcome)
    {
        switch (outcome.Result)
        {
            case LargeItemActionResult.Done:
            case LargeItemActionResult.Vanished:
                MessageText = string.Empty;
                RemoveRow(row);
                break;
            case LargeItemActionResult.AccessDenied:
                MessageText = Loc["LargeItemsAccessDenied"];
                break;
            default:
                MessageText = Loc["LargeItemsFailed"];
                break;
        }
    }

    private void RemoveRow(LargeItemRowViewModel row)
    {
        // A folder that is gone takes everything listed inside it along.
        var prefix = Path.TrimEndingDirectorySeparator(row.Path) + Path.DirectorySeparatorChar;
        bool Gone(LargeItem item) =>
            string.Equals(item.Path, row.Path, StringComparison.OrdinalIgnoreCase)
            || (row.IsFolder && item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

        foreach (var root in _driveReports.Keys.ToList())
        {
            var report = _driveReports[root];
            _driveReports[root] = report with
            {
                Files = report.Files.Where(i => !Gone(i)).ToList(),
                Folders = report.Folders.Where(i => !Gone(i)).ToList(),
            };
        }

        RebuildLists();
    }

    /// <summary>Opens Explorer on the item with it selected: the system's own explorer.exe, the path quoted,
    /// started by its full path.</summary>
    private static void LaunchExplorerSelecting(string path)
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer)
        {
            UseShellExecute = true,
            Arguments = ExplorerArguments(path),
        })?.Dispose();
    }

    /// <summary>The argument line that selects <paramref name="path"/>: <c>/select,"path"</c>.</summary>
    internal static string ExplorerArguments(string path) => "/select,\"" + path.Replace("\"", string.Empty) + "\"";
}
