using UltimateUpdater.Services.Formatting;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private static List<CleanupItemViewModel> TwoPlainFolderRows(CleanupViewModel viewModel) =>
        [Find(viewModel, "thumbnail-cache"), Find(viewModel, "shader-cache")];

    private static void Give(CleanupItemViewModel item, long bytes, string entryName = "Item")
    {
        item.Bytes = bytes;
        item.Files = 1;
        item.SetEntries([new CleanupEntry($@"C:\Fake\{entryName}", entryName, bytes, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, CleanupEntryType.Cache)]);
    }

    [Fact]
    public void Search_matches_titles_and_entry_paths_fuzzily()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var thumbnails = Find(viewModel, "thumbnail-cache");
        var temp = Find(viewModel, "windows-temp");
        Give(temp, 100, "Xqzvwkfolder");

        viewModel.SearchText = "thumbnail";
        Assert.True(thumbnails.IsVisibleUnderFilter);
        Assert.False(temp.IsVisibleUnderFilter);

        // A typo still finds it.
        viewModel.SearchText = "thumbnial";
        Assert.True(thumbnails.IsVisibleUnderFilter);

        // A row shows through a detail row's name, with its list open and only that row in it.
        viewModel.SearchText = "Xqzvwkfolder";
        Assert.True(temp.IsVisibleUnderFilter);
        Assert.True(temp.IsDetailsExpanded);
        Assert.False(thumbnails.IsVisibleUnderFilter);

        viewModel.SearchText = string.Empty;
        Assert.All(viewModel.Items, i => Assert.True(i.IsVisibleUnderFilter));
        Assert.False(temp.IsDetailsExpanded);
        Assert.False(viewModel.IsFilterActive);
    }

    [Fact]
    public void A_hidden_ticked_row_is_not_run_and_not_in_the_confirmation()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var rows = TwoPlainFolderRows(viewModel);
        Give(rows[0], 1000);
        Give(rows[1], 5000);
        SelectOnly(viewModel, rows[0], rows[1]);
        Assert.Equal(6000, viewModel.SelectedBytes);

        viewModel.SearchText = "Thumbnail";

        Assert.True(rows[1].IsSelected);
        Assert.False(rows[1].IsVisibleUnderFilter);
        Assert.True(viewModel.HasHiddenTickedRows);
        Assert.Equal(1000, viewModel.SelectedBytes);
        var detail = viewModel.BuildConfirmationDetail();
        Assert.Contains(rows[0].Title, detail);
        Assert.DoesNotContain(rows[1].Title, detail);
        Assert.False(CleanupViewModel.IsInRunScope(rows[1]));
    }

    [Fact]
    public void Totals_follow_the_filter()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var rows = TwoPlainFolderRows(viewModel);
        Give(rows[0], 1000);
        Give(rows[1], 5000);
        SelectOnly(viewModel, rows[0], rows[1]);
        var group = viewModel.Groups.First(g => g.Items.Contains(rows[1]));
        var groupBefore = group.SelectedBytes;

        viewModel.OnlyTicked = true;
        Assert.Equal(6000, viewModel.SelectedBytes);

        viewModel.SearchText = "Thumbnail";
        Assert.Equal(1000, viewModel.SelectedBytes);
        Assert.True(group.SelectedBytes <= groupBefore);
        Assert.DoesNotContain(ByteSize.Format(6000), viewModel.SelectedText);

        // Unticking the one that shows leaves nothing in scope, and the chip then hides it too.
        rows[0].IsSelected = false;
        Assert.False(rows[0].IsVisibleUnderFilter);
        Assert.Equal(0, viewModel.SelectedBytes);
        Assert.True(viewModel.ShowsNoFilterMatch);
        Assert.False(viewModel.CanClean);
    }

    [Fact]
    public void Clearing_the_filter_restores_the_full_scope()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var rows = TwoPlainFolderRows(viewModel);
        Give(rows[0], 1000);
        Give(rows[1], 5000);
        SelectOnly(viewModel, rows[0], rows[1]);
        var groupsBefore = viewModel.Groups.ToDictionary(g => g.Key, g => g.IsExpanded);

        viewModel.SearchText = "Thumbnail";
        viewModel.OnlyFound = true;
        Assert.True(viewModel.IsFilterActive);
        Assert.Equal(1000, viewModel.SelectedBytes);

        viewModel.ClearFilterCommand.Execute(null);

        Assert.False(viewModel.IsFilterActive);
        Assert.False(viewModel.HasHiddenTickedRows);
        Assert.Equal(6000, viewModel.SelectedBytes);
        Assert.All(viewModel.Items, i => Assert.True(i.IsVisibleUnderFilter));
        Assert.All(viewModel.Groups, g => Assert.True(g.IsVisibleUnderFilter));
        Assert.Equal(groupsBefore, viewModel.Groups.ToDictionary(g => g.Key, g => g.IsExpanded));
    }

    [Fact]
    public void A_search_that_matches_one_detail_row_cuts_the_run_down_to_that_row()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var row = Find(viewModel, "thumbnail-cache");
        var now = DateTimeOffset.UtcNow;
        row.Bytes = 700;
        row.Files = 3;
        row.SetEntries(
        [
            new CleanupEntry(@"C:\Fake\Alpha", "Alpha", 100, 1, now, now, CleanupEntryType.Cache),
            new CleanupEntry(@"C:\Fake\Xqzvwkfolder", "Xqzvwkfolder", 400, 1, now, now, CleanupEntryType.Cache),
            new CleanupEntry(@"C:\Fake\Beta", "Beta", 200, 1, now, now, CleanupEntryType.Cache),
        ]);
        SelectOnly(viewModel, row);
        Assert.Equal(700, viewModel.SelectedBytes);
        Assert.Empty(row.ExcludedEntryPaths);

        viewModel.SearchText = "Xqzvwkfolder";

        Assert.True(row.IsVisibleUnderFilter);
        Assert.Equal(400, row.SelectedEntryBytes);
        Assert.Equal(1, row.SelectedEntryFiles);
        Assert.Equal(400, viewModel.SelectedBytes);
        Assert.Equal([@"C:\Fake\Alpha", @"C:\Fake\Beta"], viewModel.ExcludedPathsForRun(row).OrderBy(p => p, StringComparer.Ordinal));

        // The hidden rows keep their tick: the search only narrows this run.
        Assert.All(row.Entries, e => Assert.True(e.IsSelected));

        viewModel.SearchText = string.Empty;

        Assert.Equal(700, row.SelectedEntryBytes);
        Assert.Equal(700, viewModel.SelectedBytes);
        Assert.Empty(row.ExcludedEntryPaths);
    }

    [Fact]
    public void Only_found_hides_rows_with_nothing_found()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var rows = TwoPlainFolderRows(viewModel);
        foreach (var row in rows)
            Give(row, 0);
        Give(rows[1], 4000);
        foreach (var row in rows)
            row.IsScanning = false;

        viewModel.OnlyFound = true;

        Assert.True(rows[0].ShowsNothingFound);
        Assert.False(rows[0].IsVisibleUnderFilter);
        Assert.True(rows[1].IsVisibleUnderFilter);
    }

    [Fact]
    public void A_search_that_matches_only_some_disk_cleanup_parts_takes_the_row_out_of_the_run()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var row = viewModel.Items.First(i => i.Target.Kind == CleanupKind.DiskCleanup);
        var now = DateTimeOffset.UtcNow;
        row.Bytes = 700;
        row.Files = 3;
        row.SetEntries(
        [
            new CleanupEntry(@"C:\Fake\Alpha", "Alpha", 300, 1, now, now, CleanupEntryType.Cache),
            new CleanupEntry(@"C:\Fake\Xqzvwkpart", "Xqzvwkpart", 400, 1, now, now, CleanupEntryType.Cache),
        ]);
        SelectOnly(viewModel, row);
        Assert.True(CleanupViewModel.IsInRunScope(row));
        Assert.False(viewModel.HasHiddenTickedRows);

        viewModel.SearchText = "Xqzvwkpart";

        // The row shows (a part matches), yet Windows' cleanup would clean every part: so it is not run, and the hint says so.
        Assert.True(row.IsVisibleUnderFilter);
        Assert.False(CleanupViewModel.IsInRunScope(row));
        Assert.True(viewModel.HasHiddenTickedRows);

        viewModel.SearchText = string.Empty;

        Assert.True(CleanupViewModel.IsInRunScope(row));
        Assert.False(viewModel.HasHiddenTickedRows);
    }

    [Fact]
    public void A_search_on_a_row_with_entries_past_the_cap_takes_the_row_out_of_the_run()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var row = Find(viewModel, "thumbnail-cache");
        var now = DateTimeOffset.UtcNow;
        row.Bytes = 900;
        row.Files = 4;
        row.SetEntries(
        [
            new CleanupEntry(@"C:\Fake\Alpha", "Alpha", 100, 1, now, now, CleanupEntryType.Cache),
            new CleanupEntry(@"C:\Fake\Xqzvwkfolder", "Xqzvwkfolder", 400, 1, now, now, CleanupEntryType.Cache),
        ], omittedCount: 2, omittedBytes: 400);
        SelectOnly(viewModel, row);

        viewModel.SearchText = "Xqzvwkfolder";

        // The omitted rows are not in the list, so no exclusion could keep them out: the row is not run, and the hint says so.
        Assert.True(row.IsVisibleUnderFilter);
        Assert.False(CleanupViewModel.IsInRunScope(row));
        Assert.True(viewModel.HasHiddenTickedRows);

        viewModel.SearchText = string.Empty;

        Assert.True(CleanupViewModel.IsInRunScope(row));
        Assert.False(viewModel.HasHiddenTickedRows);
    }

    [Fact]
    public void A_search_on_a_recycle_bin_drive_with_omitted_items_drops_them_from_the_figure_and_the_note()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var row = Find(viewModel, "recycle-bin");
        var now = DateTimeOffset.UtcNow;
        row.Bytes = 1000;
        row.Files = 5;
        row.SetEntries(
            [
                new CleanupEntry(@"C:\$Recycle.Bin\S\$R1", "Alpha", 100, 1, now, now, CleanupEntryType.Cache, @"C:\Docs\Alpha.txt"),
                new CleanupEntry(@"C:\$Recycle.Bin\S\$R2", "Beta", 200, 1, now, now, CleanupEntryType.Cache, @"C:\Docs\Beta.txt"),
            ],
            3, 700,
            [new RecycleBinDriveSummary(@"C:\", @"C:\", 5, 2, 1000, 300, DetailsAvailable: true)]);
        SelectOnly(viewModel, row);
        Assert.Equal(1000, row.SelectedEntryBytes);
        Assert.All(row.Entries, e => Assert.Equal(string.Format(LocalizationService.Instance["CleanupMoreEntries"], 3, ByteSize.Format(700)), e.GroupNoteText));

        viewModel.SearchText = "Alpha";

        // Beta is hidden, so the drive is cleaned from the listed rows only: the omitted items stay in the bin.
        Assert.Equal(100, row.SelectedEntryBytes);
        Assert.Equal(1, row.SelectedEntryFiles);
        Assert.All(row.Entries, e => Assert.Contains("not removed", e.GroupNoteText));

        viewModel.SearchText = string.Empty;

        Assert.Equal(1000, row.SelectedEntryBytes);
        Assert.Equal(5, row.SelectedEntryFiles);
        Assert.All(row.Entries, e => Assert.DoesNotContain("not removed", e.GroupNoteText));
    }

    [Fact]
    public void Unticking_a_recycle_bin_row_drops_its_bytes_and_the_drives_omitted_items_from_the_figure()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var row = Find(viewModel, "recycle-bin");
        var now = DateTimeOffset.UtcNow;
        row.Bytes = 1000;
        row.Files = 5;
        row.SetEntries(
            [
                new CleanupEntry(@"C:\$Recycle.Bin\S\$R1", "Alpha", 100, 1, now, now, CleanupEntryType.Cache, @"C:\Docs\Alpha.txt"),
                new CleanupEntry(@"C:\$Recycle.Bin\S\$R2", "Beta", 200, 1, now, now, CleanupEntryType.Cache, @"C:\Docs\Beta.txt"),
            ],
            3, 700,
            [new RecycleBinDriveSummary(@"C:\", @"C:\", 5, 2, 1000, 300, DetailsAvailable: true)]);
        SelectOnly(viewModel, row);
        Assert.Equal(1000, row.SelectedEntryBytes);

        row.Entries[0].IsSelected = false;

        // The drive is cleaned from the ticked listed rows only: the unticked row and the omitted items stay in the bin.
        Assert.Equal(200, row.SelectedEntryBytes);
        Assert.Equal(1, row.SelectedEntryFiles);
        Assert.All(row.Entries, e => Assert.Contains("not removed", e.GroupNoteText));

        row.Entries[0].IsSelected = true;

        Assert.Equal(1000, row.SelectedEntryBytes);
        Assert.Equal(5, row.SelectedEntryFiles);
        Assert.All(row.Entries, e => Assert.DoesNotContain("not removed", e.GroupNoteText));
    }
}
