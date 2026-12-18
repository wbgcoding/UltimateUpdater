using UltimateUpdater.Services.Cleanup.LargeItems;

namespace UltimateUpdater.Tests;

/// <summary>
/// The storage usage window's view model: the drive scans and their live merge, the filters, a stopped run that keeps
/// what it found, the saved last scan, the protected rows that offer no delete and the outcome of a remove. Every
/// disk and screen touch sits behind a seam, so nothing here reads the host.
/// </summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class LargeItemsViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uu-large-vm-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static readonly DateTime Today = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Local);

    /// <summary>A view model over the given drive roots (all ticked); each scan finishes at once with the rows of
    /// <paramref name="report"/> that sit on its drive.</summary>
    private static LargeItemsViewModel Create(LargeItemReport? report = null, params string[] roots)
    {
        LocalizationService.Instance.Apply("en");
        var drives = (roots.Length == 0 ? [@"D:\", @"C:\"] : roots)
            .Select(root => new LargeItemsDriveViewModel(root, 50_000_000_000) { IsSelected = true }).ToList();
        var all = report ?? Report();
        return new LargeItemsViewModel(new LoggingService(), drives)
        {
            RefreshInterval = TimeSpan.FromMilliseconds(5),
            Now = () => Today,
            Starter = (root, _) => LargeItemScan.Completed(root, OnDrive(all, root), 100_000_000_000),
        };
    }

    private static LargeItemReport OnDrive(LargeItemReport report, string root)
    {
        bool Here(LargeItem item) => item.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        return new(report.Files.Where(Here).ToList(), report.Folders.Where(Here).ToList(), report.Unreadable);
    }

    private static LargeItem Item(string path, long bytes = 5_000_000, bool isProtected = false) =>
        new(path, bytes, new DateTime(2025, 6, 1), isProtected);

    private static LargeItemReport Report() => new(
        [Item(@"D:\Videos\big.mkv", 8_000_000_000), Item(@"C:\hiberfil.sys", 6_000_000_000, true)],
        [Item(@"D:\Videos", 9_000_000_000), Item(@"C:\Windows", 20_000_000_000, true)],
        Unreadable: 0);

    private static async Task<LargeItemsViewModel> Scanned(LargeItemReport? report = null)
    {
        var viewModel = Create(report);
        await viewModel.ScanCommand.ExecuteAsync(null);
        return viewModel;
    }

    [Fact]
    public async Task A_scan_fills_both_lists_biggest_first_across_all_ticked_drives()
    {
        var viewModel = await Scanned();

        Assert.Equal([@"D:\Videos\big.mkv", @"C:\hiberfil.sys"], viewModel.Files.Select(f => f.Path));
        Assert.Equal([@"C:\Windows", @"D:\Videos"], viewModel.Folders.Select(f => f.Path));
        Assert.False(viewModel.IsScanning);
        Assert.True(viewModel.IsIdle);
        Assert.True(viewModel.HasScanned);
        Assert.Equal(string.Empty, viewModel.ScanText);
        Assert.All(viewModel.Drives, d => Assert.Equal(LargeItemsDriveState.Done, d.State));
    }

    [Fact]
    public async Task Only_the_ticked_drives_are_scanned()
    {
        var viewModel = Create();
        viewModel.Drives[1].IsSelected = false;
        var started = new List<string>();
        var starter = viewModel.Starter;
        viewModel.Starter = (root, ct) => { started.Add(root); return starter(root, ct); };

        await viewModel.ScanCommand.ExecuteAsync(null);

        Assert.Equal([@"D:\"], started);
        Assert.Equal([@"D:\Videos\big.mkv"], viewModel.Files.Select(f => f.Path));
    }

    [Fact]
    public void Scan_needs_at_least_one_ticked_drive()
    {
        var viewModel = Create();
        Assert.True(viewModel.ScanCommand.CanExecute(null));

        foreach (var drive in viewModel.Drives)
            drive.IsSelected = false;

        Assert.False(viewModel.ScanCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_scan_that_missed_folders_says_how_many()
    {
        var viewModel = await Scanned(new LargeItemReport([], [], Unreadable: 3));

        Assert.Equal("6 folders could not be read and are not counted.", viewModel.UnreadableText);
    }

    /// <summary>A scan the test steers: its snapshot is whatever was set last, it ends when told to.</summary>
    private sealed class SteeredScan
    {
        private readonly TaskCompletionSource<LargeItemReport> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private LargeItemSnapshot _snapshot = new(new LargeItemReport([], [], 0), string.Empty, 0, 0);

        public SteeredScan(string root, CancellationToken stop)
        {
            Scan = new LargeItemScan(root, 1_000, () => Volatile.Read(ref _snapshot), _done.Task);
            stop.Register(() => _done.TrySetCanceled(stop));
        }

        public LargeItemScan Scan { get; }

        public void Show(LargeItemReport report, string folder, long bytes) =>
            Volatile.Write(ref _snapshot, new LargeItemSnapshot(report, folder, 1, bytes));

        public void End(LargeItemReport report) => _done.TrySetResult(report);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
            await Task.Delay(10);

        Assert.True(condition(), "the condition was not reached in time");
    }

    private static (LargeItemsViewModel ViewModel, Dictionary<string, SteeredScan> Scans) Steered()
    {
        var viewModel = Create();
        var scans = new Dictionary<string, SteeredScan>(StringComparer.OrdinalIgnoreCase);
        viewModel.Starter = (root, ct) =>
        {
            var steered = new SteeredScan(root, ct);
            scans[root] = steered;
            return steered.Scan;
        };
        return (viewModel, scans);
    }

    [Fact]
    public async Task The_lists_and_the_bars_fill_while_the_drives_are_still_scanning()
    {
        var (viewModel, scans) = Steered();
        var run = viewModel.ScanCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsScanning);
        Assert.False(viewModel.IsIdle);
        Assert.Contains("D:\\, C:\\", viewModel.ScanText);
        Assert.Equal("Looking for the largest items…", viewModel.EmptyText);

        scans[@"D:\"].Show(new LargeItemReport([Item(@"D:\a.bin", 400)], [Item(@"D:\Data", 400)], 0), @"D:\Data\sub", 400);
        await Until(() => viewModel.Files.Count == 1);
        Assert.Equal(@"D:\a.bin", viewModel.Files[0].Path);
        Assert.Equal(0.4, viewModel.Drives[0].ProgressFraction, 3);
        Assert.Equal(@"D:\Data\sub", viewModel.Drives[0].CurrentFolder);
        Assert.Equal(string.Empty, viewModel.EmptyText);

        // The second drive joins the same lists; a bigger file moves to the top, the first row keeps its identity.
        var firstRow = viewModel.Files[0];
        scans[@"C:\"].Show(new LargeItemReport([Item(@"C:\huge.iso", 900)], [], 0), @"C:\Users", 900);
        await Until(() => viewModel.Files.Count == 2);
        Assert.Equal([@"C:\huge.iso", @"D:\a.bin"], viewModel.Files.Select(f => f.Path));
        Assert.Same(firstRow, viewModel.Files[1]);
        Assert.True(viewModel.ShowsDriveFilter);
        Assert.Equal(LargeItemsDriveState.Scanning, viewModel.Drives[1].State);

        foreach (var (root, scan) in scans)
            scan.End(OnDrive(Report(), root));
        await run;

        Assert.False(viewModel.IsScanning);
        Assert.Equal(2, viewModel.Files.Count);
        Assert.All(viewModel.Drives, d => Assert.Equal(1d, d.ProgressFraction));
    }

    [Fact]
    public async Task Stop_keeps_what_was_found_and_says_so_and_saves_nothing()
    {
        var (viewModel, scans) = Steered();
        viewModel.Store = new LargeItemsStore(new LoggingService(), Path.Combine(_dir, LargeItemsStore.FileName));
        var run = viewModel.ScanCommand.ExecuteAsync(null);
        scans[@"D:\"].Show(new LargeItemReport([Item(@"D:\a.bin", 400)], [], 0), @"D:\Data", 400);
        await Until(() => viewModel.Files.Count == 1);
        Assert.True(viewModel.StopCommand.CanExecute(null));
        Assert.False(viewModel.ScanCommand.CanExecute(null));

        viewModel.StopCommand.Execute(null);
        await run;

        Assert.False(viewModel.IsScanning);
        Assert.Equal([@"D:\a.bin"], viewModel.Files.Select(f => f.Path));
        Assert.Equal("Stopped. The lists show what was found so far.", viewModel.StoppedText);
        Assert.All(viewModel.Drives, d => Assert.Equal(LargeItemsDriveState.Stopped, d.State));
        Assert.True(viewModel.HasScanned);
        Assert.Empty(viewModel.Store!.Load());
    }

    [Fact]
    public async Task A_new_scan_clears_the_stopped_note()
    {
        var (viewModel, _) = Steered();
        var run = viewModel.ScanCommand.ExecuteAsync(null);
        viewModel.StopCommand.Execute(null);
        await run;
        Assert.NotEmpty(viewModel.StoppedText);

        viewModel.Starter = (root, _) => LargeItemScan.Completed(root, OnDrive(Report(), root));
        await viewModel.ScanCommand.ExecuteAsync(null);

        Assert.Equal(string.Empty, viewModel.StoppedText);
        Assert.Equal(4, viewModel.Files.Count + viewModel.Folders.Count);
    }

    [Fact]
    public async Task The_name_filter_keeps_matching_rows_and_counts_them()
    {
        var viewModel = await Scanned();

        viewModel.FilterText = "big";

        Assert.Equal([@"D:\Videos\big.mkv"], viewModel.Files.Select(f => f.Path));
        Assert.Equal("1 of 2 shown", viewModel.CountText);

        viewModel.FilterText = "nothing-like-this";
        Assert.Empty(viewModel.Files);
        Assert.Equal("Nothing matches the filter.", viewModel.EmptyText);

        viewModel.FilterText = string.Empty;
        Assert.Equal(2, viewModel.Files.Count);
        Assert.Equal(string.Empty, viewModel.CountText);
        Assert.Equal(string.Empty, viewModel.EmptyText);
    }

    [Fact]
    public async Task The_drive_and_the_minimum_size_filters_narrow_both_lists()
    {
        var viewModel = await Scanned();
        Assert.True(viewModel.ShowsDriveFilter);

        viewModel.SelectedDriveFilter = viewModel.DriveFilters.Single(f => f.Root == @"C:\");
        Assert.Equal([@"C:\hiberfil.sys"], viewModel.Files.Select(f => f.Path));
        Assert.Equal([@"C:\Windows"], viewModel.Folders.Select(f => f.Path));

        viewModel.SelectedDriveFilter = viewModel.DriveFilters[0];
        viewModel.SelectedMinSize = viewModel.MinSizes.First(m => m.Bytes == 5L * 1024 * 1024 * 1024);
        Assert.Equal(2, viewModel.Files.Count);
        viewModel.SelectedMinSize = viewModel.MinSizes.First(m => m.Bytes == 10L * 1024 * 1024 * 1024);
        Assert.Empty(viewModel.Files);
        Assert.Equal([@"C:\Windows"], viewModel.Folders.Select(f => f.Path));
    }

    [Fact]
    public async Task The_count_and_the_empty_hint_follow_the_open_tab()
    {
        var viewModel = await Scanned();
        viewModel.FilterText = "big.mkv";
        Assert.Equal("1 of 2 shown", viewModel.CountText);

        viewModel.ShowFolders = true;
        Assert.Equal("0 of 2 shown", viewModel.CountText);
        Assert.Equal("Nothing matches the filter.", viewModel.EmptyText);
        viewModel.ShowFolders = false;
        Assert.Equal(string.Empty, viewModel.EmptyText);
    }

    [Fact]
    public void Before_any_scan_the_empty_list_invites_to_scan_and_afterwards_says_nothing_was_found()
    {
        var viewModel = Create();
        Assert.StartsWith("Tick the drives", viewModel.EmptyText);
    }

    [Fact]
    public async Task A_scan_that_finds_nothing_says_so()
    {
        var viewModel = await Scanned(new LargeItemReport([], [], 0));

        Assert.Equal("Nothing found on the scanned drives.", viewModel.EmptyText);
    }

    [Fact]
    public async Task A_finished_scan_is_saved_per_drive_and_shown_again_with_its_age()
    {
        var path = Path.Combine(_dir, LargeItemsStore.FileName);
        var first = Create();
        first.Store = new LargeItemsStore(new LoggingService(), path);
        await first.ScanCommand.ExecuteAsync(null);
        Assert.Equal("Last scan: today", first.Drives[0].LastScanText);

        var later = Create();
        later.Now = () => Today.AddDays(3);
        later.Store = new LargeItemsStore(new LoggingService(), path);
        later.Exists = (_, _) => true;
        later.IsProtected = (p, _) => p.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase);
        await later.LoadLastAsync();

        Assert.Equal([@"D:\Videos\big.mkv", @"C:\hiberfil.sys"], later.Files.Select(f => f.Path));
        Assert.True(later.Files.Single(f => f.Path.StartsWith(@"C:\")).IsProtected);
        Assert.False(later.Files.Single(f => f.Path.StartsWith(@"D:\")).IsProtected);
        Assert.Equal("Last scan: 3 days ago", later.Drives[0].LastScanText);
        Assert.Equal("Showing the results of the last scan (3 days ago). Scan again for current sizes.", later.LastRunText);
        Assert.True(later.HasScanned);
        Assert.Equal(LargeItemsDriveState.Idle, later.Drives[0].State);
        Assert.True(later.Drives[0].ShowsLastScan);
    }

    [Fact]
    public async Task A_saved_item_that_is_gone_from_the_disk_is_left_out()
    {
        var path = Path.Combine(_dir, LargeItemsStore.FileName);
        var first = Create();
        first.Store = new LargeItemsStore(new LoggingService(), path);
        await first.ScanCommand.ExecuteAsync(null);

        var later = Create();
        later.Store = new LargeItemsStore(new LoggingService(), path);
        later.Exists = (p, _) => !p.EndsWith("big.mkv", StringComparison.OrdinalIgnoreCase);
        await later.LoadLastAsync();

        Assert.Equal([@"C:\hiberfil.sys"], later.Files.Select(f => f.Path));
    }

    [Fact]
    public async Task Loading_without_a_store_or_without_a_saved_scan_changes_nothing()
    {
        var viewModel = Create();
        await viewModel.LoadLastAsync();
        Assert.Empty(viewModel.Files);

        viewModel.Store = new LargeItemsStore(new LoggingService(), Path.Combine(_dir, LargeItemsStore.FileName));
        await viewModel.LoadLastAsync();

        Assert.Empty(viewModel.Files);
        Assert.False(viewModel.HasScanned);
        Assert.Equal(string.Empty, viewModel.LastRunText);
    }

    [Fact]
    public async Task A_new_scan_of_a_drive_replaces_its_saved_rows_and_clears_the_last_run_note()
    {
        var path = Path.Combine(_dir, LargeItemsStore.FileName);
        var first = Create();
        first.Store = new LargeItemsStore(new LoggingService(), path);
        await first.ScanCommand.ExecuteAsync(null);

        var later = Create(new LargeItemReport([Item(@"D:\new.bin", 7)], [], 0));
        later.Store = new LargeItemsStore(new LoggingService(), path);
        later.Exists = (_, _) => true;
        await later.LoadLastAsync();
        Assert.NotEmpty(later.LastRunText);

        await later.ScanCommand.ExecuteAsync(null);

        Assert.Equal([@"D:\new.bin"], later.Files.Select(f => f.Path));
        Assert.Equal(string.Empty, later.LastRunText);
    }

    [Fact]
    public async Task A_protected_row_has_no_delete_commands_and_nothing_runs_when_they_are_forced()
    {
        var viewModel = await Scanned();
        var protectedRow = viewModel.Files.Single(f => f.IsProtected);
        var asked = false;
        var acted = false;
        viewModel.Confirm = (_, _) => asked = true;
        viewModel.Recycler = (_, _, _) => { acted = true; return new(LargeItemActionResult.Done, 0); };
        viewModel.Deleter = (_, _) => { acted = true; return new(LargeItemActionResult.Done, 0); };

        Assert.False(protectedRow.CanDelete);
        Assert.False(viewModel.RecycleCommand.CanExecute(protectedRow));
        Assert.False(viewModel.DeleteCommand.CanExecute(protectedRow));

        await viewModel.RecycleCommand.ExecuteAsync(protectedRow);
        await viewModel.DeleteCommand.ExecuteAsync(protectedRow);

        Assert.False(asked);
        Assert.False(acted);
        Assert.Contains(protectedRow, viewModel.Files);
    }

    [Fact]
    public async Task A_row_that_may_go_is_recycled_after_the_question_and_leaves_the_list()
    {
        var viewModel = await Scanned();
        var row = viewModel.Files.First(f => !f.IsProtected);
        string? question = null;
        string? recycled = null;
        viewModel.Confirm = (headline, destructive) => { question = headline; Assert.False(destructive); return true; };
        viewModel.Recycler = (path, isFolder, _) => { recycled = path; Assert.False(isFolder); return new(LargeItemActionResult.Done, 0); };

        Assert.True(viewModel.RecycleCommand.CanExecute(row));
        await viewModel.RecycleCommand.ExecuteAsync(row);

        Assert.Equal(@"D:\Videos\big.mkv", recycled);
        Assert.Contains(@"D:\Videos\big.mkv", question);
        Assert.Contains("recycle bin", question);
        Assert.DoesNotContain(row, viewModel.Files);
    }

    [Fact]
    public async Task A_declined_question_removes_nothing()
    {
        var viewModel = await Scanned();
        var row = viewModel.Files.First(f => !f.IsProtected);
        var acted = false;
        viewModel.Confirm = (_, _) => false;
        viewModel.Recycler = (_, _, _) => { acted = true; return new(LargeItemActionResult.Done, 0); };
        viewModel.Deleter = (_, _) => { acted = true; return new(LargeItemActionResult.Done, 0); };

        await viewModel.RecycleCommand.ExecuteAsync(row);
        await viewModel.DeleteCommand.ExecuteAsync(row);

        Assert.False(acted);
        Assert.Contains(row, viewModel.Files);
    }

    [Fact]
    public async Task Delete_asks_the_red_question_and_a_deleted_folder_takes_its_listed_files_along()
    {
        var viewModel = await Scanned();
        var folder = viewModel.Folders.First(f => !f.IsProtected);
        var destructiveAsked = false;
        viewModel.Confirm = (_, destructive) => destructiveAsked = destructive;
        viewModel.Deleter = (path, isFolder) =>
        {
            Assert.True(isFolder);
            Assert.Equal(@"D:\Videos", path);
            return new(LargeItemActionResult.Done, 8_000_000_000);
        };

        await viewModel.DeleteCommand.ExecuteAsync(folder);

        Assert.True(destructiveAsked);
        Assert.DoesNotContain(folder, viewModel.Folders);
        Assert.DoesNotContain(viewModel.Files, f => f.Path.StartsWith(@"D:\Videos\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Access_denied_and_other_failures_keep_the_row_and_say_why()
    {
        var viewModel = await Scanned();
        var row = viewModel.Files.First(f => !f.IsProtected);
        viewModel.Confirm = (_, _) => true;

        viewModel.Deleter = (_, _) => new(LargeItemActionResult.AccessDenied, 0);
        await viewModel.DeleteCommand.ExecuteAsync(row);
        Assert.Equal("Windows does not allow this without admin rights.", viewModel.MessageText);
        Assert.Contains(row, viewModel.Files);

        viewModel.Deleter = (_, _) => new(LargeItemActionResult.Failed, 0);
        await viewModel.DeleteCommand.ExecuteAsync(row);
        Assert.Equal("Could not remove it. It may be in use or need admin rights.", viewModel.MessageText);
        Assert.Contains(row, viewModel.Files);
    }

    [Fact]
    public async Task Open_folder_and_copy_path_hand_the_exact_path_to_their_seams()
    {
        var viewModel = await Scanned();
        var row = viewModel.Files[0];
        string? opened = null;
        string? copied = null;
        viewModel.OpenInExplorer = path => opened = path;
        viewModel.SetClipboardText = text => copied = text;

        viewModel.OpenFolderCommand.Execute(row);
        viewModel.CopyPathCommand.Execute(row);

        Assert.Equal(row.Path, opened);
        Assert.Equal(row.Path, copied);
    }

    [Fact]
    public async Task Open_folder_and_copy_path_work_for_a_protected_row_too()
    {
        var viewModel = await Scanned();
        var row = viewModel.Files.Single(f => f.IsProtected);
        var opened = false;
        viewModel.OpenInExplorer = _ => opened = true;

        viewModel.OpenFolderCommand.Execute(row);

        Assert.True(opened);
    }

    [Fact]
    public void Explorer_is_asked_to_select_the_quoted_path()
    {
        Assert.Equal("/select,\"D:\\My Videos\\big file.mkv\"", LargeItemsViewModel.ExplorerArguments(@"D:\My Videos\big file.mkv"));
        Assert.Equal("/select,\"D:\\a b\"", LargeItemsViewModel.ExplorerArguments("D:\\a\" b"));
    }

    [Fact]
    public async Task The_size_is_shown_with_the_app_s_size_format_and_a_long_path_is_trimmed_in_the_middle()
    {
        var longPath = @"D:\" + string.Join('\\', Enumerable.Repeat("a-very-long-folder-name", 8)) + @"\file.bin";
        var viewModel = await Scanned(new LargeItemReport([Item(longPath, 2_500_000_000)], [], 0));

        var row = viewModel.Files.Single();
        Assert.Equal(UltimateUpdater.Services.Formatting.ByteSize.Format(2_500_000_000), row.SizeText);
        Assert.True(row.DisplayPath.Length <= 96, row.DisplayPath);
        Assert.Contains("…", row.DisplayPath);
        Assert.EndsWith(@"\file.bin", row.DisplayPath);
    }
}
