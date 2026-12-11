using UltimateUpdater.Services.Cleanup.LargeItems;

namespace UltimateUpdater.Tests;

/// <summary>
/// The "What else is big?" window's view model: scan, list, the protected rows that offer no delete, and the
/// outcome of a remove. Every disk and screen touch sits behind a seam, so nothing here reads the host.
/// </summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class LargeItemsViewModelTests
{
    private static LargeItemsViewModel Create(LargeItemReport? report = null)
    {
        LocalizationService.Instance.Apply("en");
        return new LargeItemsViewModel(new LoggingService())
        {
            Scanner = (_, _, _) => Task.FromResult(report ?? Report()),
        };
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
        viewModel.SelectedDrive = new LargeItemsDriveViewModel(@"D:\", @"D:\");
        await viewModel.ScanCommand.ExecuteAsync(null);
        return viewModel;
    }

    [Fact]
    public async Task A_scan_fills_both_lists_in_the_order_the_scanner_gave()
    {
        var viewModel = await Scanned();

        Assert.Equal([@"D:\Videos\big.mkv", @"C:\hiberfil.sys"], viewModel.Files.Select(f => f.Path));
        Assert.Equal([@"D:\Videos", @"C:\Windows"], viewModel.Folders.Select(f => f.Path));
        Assert.False(viewModel.IsScanning);
        Assert.True(viewModel.HasScanned);
        Assert.Equal(string.Empty, viewModel.ScanText);
    }

    [Fact]
    public async Task A_scan_that_missed_folders_says_how_many()
    {
        var viewModel = await Scanned(new LargeItemReport([], [], Unreadable: 3));

        Assert.Equal("3 folders could not be read and are not counted.", viewModel.UnreadableText);
    }

    [Fact]
    public async Task A_stopped_scan_leaves_the_list_empty_and_the_window_idle()
    {
        var viewModel = Create();
        viewModel.SelectedDrive = new LargeItemsDriveViewModel(@"D:\", @"D:\");
        viewModel.Scanner = async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Report();
        };

        var scan = viewModel.ScanCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsScanning);
        Assert.True(viewModel.StopCommand.CanExecute(null));
        Assert.False(viewModel.ScanCommand.CanExecute(null));

        viewModel.StopCommand.Execute(null);
        await scan;

        Assert.False(viewModel.IsScanning);
        Assert.Empty(viewModel.Files);
        Assert.False(viewModel.HasScanned);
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
