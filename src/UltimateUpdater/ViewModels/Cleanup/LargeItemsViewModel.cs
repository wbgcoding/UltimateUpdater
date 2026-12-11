using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.LargeItems;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One fixed drive in the drive list: its root and the caption with the free space.</summary>
public sealed record LargeItemsDriveViewModel(string Root, string Caption);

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
    }

    public string Path { get; }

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
/// The "What else is big?" window: scans one drive for its largest files and folders and lets the user look
/// at them, open them in Explorer, copy the path and, for what is not protected, move it to the recycle bin
/// or delete it. Everything that touches the disk or the screen sits behind a seam so tests drive it without.
/// </summary>
public sealed partial class LargeItemsViewModel : ObservableObject
{
    /// <summary>How many files and how many folders the lists hold.</summary>
    internal const int TopCount = 100;

    private readonly LoggingService _logging;
    private CancellationTokenSource? _scan;

    public LargeItemsViewModel(LoggingService logging)
    {
        _logging = logging;
        Drives = ReadDrives();
        SelectedDrive = Drives.FirstOrDefault(d => string.Equals(d.Root, CleanupDriveSpace.SystemRoot(), StringComparison.OrdinalIgnoreCase))
                        ?? Drives.FirstOrDefault();
    }

    public LocalizationService Loc => LocalizationService.Instance;

    /// <summary>The fixed drives that are ready, the system drive first.</summary>
    public IReadOnlyList<LargeItemsDriveViewModel> Drives { get; }

    public ObservableCollection<LargeItemRowViewModel> Files { get; } = [];

    public ObservableCollection<LargeItemRowViewModel> Folders { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private LargeItemsDriveViewModel? selectedDrive;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    [NotifyCanExecuteChangedFor(nameof(RecycleCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private bool isScanning;

    /// <summary>"Scanning D:\Games…" while the scan runs, empty otherwise.</summary>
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

    /// <summary>True once a scan finished, so an empty list reads as "nothing found" rather than "not scanned".</summary>
    [ObservableProperty]
    private bool hasScanned;

    public bool HasStatus => ScanText.Length > 0 || UnreadableText.Length > 0 || MessageText.Length > 0;

    // Seams, replaced by tests.

    internal Func<string, IProgress<LargeItemProgress>, CancellationToken, Task<LargeItemReport>> Scanner { get; set; } =
        (root, progress, ct) => LargeItemScanner.ScanAsync(root, TopCount, progress, ct);

    internal Func<string, bool, CancellationToken, LargeItemActionOutcome> Recycler { get; set; } = (_, _, _) =>
        new(LargeItemActionResult.Refused, 0);

    internal Func<string, bool, LargeItemActionOutcome> Deleter { get; set; } = (_, _) =>
        new(LargeItemActionResult.Refused, 0);

    /// <summary>Asks the confirm question (headline); the real one shows the app's dialog.</summary>
    internal Func<string, bool, bool> Confirm { get; set; } = (headline, destructive) =>
        Dialogs.Confirm(headline, string.Empty, destructive: destructive);

    internal Action<string> OpenInExplorer { get; set; } = LaunchExplorerSelecting;

    internal Action<string> SetClipboardText { get; set; } = text => System.Windows.Clipboard.SetText(text);

    /// <summary>Wires the real removal for the window; tests set their own.</summary>
    internal void UseRealActions()
    {
        Recycler = (path, isFolder, ct) => LargeItemDeleter.Recycle(path, isFolder, _logging, ct);
        Deleter = (path, isFolder) => LargeItemDeleter.Delete(path, isFolder, _logging);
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

                    list.Add(new(drive.Name, string.Format(
                        CultureInfo.CurrentUICulture, "{0}  ({1})", drive.Name, ByteSize.Format(drive.AvailableFreeSpace))));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // a drive that cannot be queried is left out
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // no drive list at all: the combo stays empty and Scan stays off
        }

        return list;
    }

    private bool CanScan() => !IsScanning && SelectedDrive is not null;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        if (SelectedDrive is not { } drive)
            return;

        using var cts = new CancellationTokenSource();
        _scan = cts;
        IsScanning = true;
        MessageText = string.Empty;
        UnreadableText = string.Empty;
        ScanText = string.Format(CultureInfo.CurrentUICulture, Loc["LargeItemsScanning"], drive.Root);
        Files.Clear();
        Folders.Clear();

        var progress = new Progress<LargeItemProgress>(p =>
            ScanText = string.Format(
                CultureInfo.CurrentUICulture, Loc["LargeItemsScanning"], CleanupViewModel.TrimMiddle(p.CurrentFolder, 60)));

        try
        {
            var report = await Scanner(drive.Root, progress, cts.Token);
            foreach (var item in report.Files)
                Files.Add(new(item, isFolder: false, this));
            foreach (var item in report.Folders)
                Folders.Add(new(item, isFolder: true, this));

            if (report.Unreadable > 0)
                UnreadableText = string.Format(CultureInfo.CurrentUICulture, Loc["LargeItemsUnreadable"], report.Unreadable);

            HasScanned = true;
        }
        catch (OperationCanceledException)
        {
            // Stop: whatever was found is dropped, the list shows nothing half done.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.Warn($"Large items: scan of '{drive.Root}' failed: {ex.Message}");
        }
        finally
        {
            ScanText = string.Empty;
            IsScanning = false;
            _scan = null;
        }
    }

    [RelayCommand(CanExecute = nameof(IsScanning))]
    private void Stop() => _scan?.Cancel();

    /// <summary>Ends a running scan; the window calls it on close.</summary>
    internal void CancelScan() => _scan?.Cancel();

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
        Files.Remove(row);
        Folders.Remove(row);

        // A folder that is gone takes everything listed inside it along.
        if (row.IsFolder)
        {
            var prefix = Path.TrimEndingDirectorySeparator(row.Path) + Path.DirectorySeparatorChar;
            foreach (var inside in Files.Where(f => f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                Files.Remove(inside);
            foreach (var inside in Folders.Where(f => f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                Folders.Remove(inside);
        }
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
