using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The Browser section's tiles: one per browser, a tri-state box that ticks only the harmless sub-rows, a size that sums the sub-rows.</summary>
public sealed class CleanupBrowserTileTests
{
    private static InstalledBrowser Fake(string id, string name, BrowserFamily family) =>
        new(id, name, family, [id], [new BrowserProfile("Default", $@"C:\fake\{id}\Default", $@"C:\fake\{id}\Default")]);

    private static (CleanupGroupViewModel Group, List<CleanupItemViewModel> Rows) BuildGroup()
    {
        var rows = CleanupCatalog.BrowserTargets([Fake("edge", "Microsoft Edge", BrowserFamily.Chromium), Fake("firefox", "Firefox", BrowserFamily.Firefox)])
            .Select(t => new CleanupItemViewModel(t, () => { }))
            .ToList();
        foreach (var row in rows)
            row.IsScanning = false;

        return (new CleanupGroupViewModel(CleanupGroupKey.Browser, rows), rows);
    }

    private static CleanupItemViewModel Row(IEnumerable<CleanupItemViewModel> rows, string browser, BrowserDataKind kind) =>
        rows.Single(r => r.Target.Browser!.Browser.Id == browser && r.Target.Browser.Kind == kind);

    [Fact]
    public void The_browser_group_builds_one_tile_per_browser_holding_all_of_its_rows()
    {
        var (group, rows) = BuildGroup();

        Assert.True(group.HasBrowserTiles);
        Assert.False(group.ShowsFlatItems);
        Assert.Equal(["edge", "firefox"], group.BrowserTiles.Select(t => t.Id));
        Assert.Equal("Microsoft Edge", group.BrowserTiles[0].Name);
        Assert.Equal(rows.Count, group.BrowserTiles.Sum(t => t.Children.Count));
        Assert.All(group.BrowserTiles, t => Assert.All(t.Children, c => Assert.Equal(t.Id, c.Target.Browser!.Browser.Id)));
        Assert.False(group.BrowserTiles[0].IsExpanded);
    }

    [Fact]
    public void Another_group_never_builds_tiles()
    {
        var (_, rows) = BuildGroup();

        var other = new CleanupGroupViewModel(CleanupGroupKey.Caches, rows);

        Assert.False(other.HasBrowserTiles);
        Assert.True(other.ShowsFlatItems);
    }

    [Fact]
    public void The_tile_box_is_off_with_nothing_ticked_and_ticks_only_the_harmless_sub_rows()
    {
        var (group, rows) = BuildGroup();
        var tile = group.BrowserTiles[0];

        Assert.False(tile.IsSelected);

        tile.ToggleSelectionCommand.Execute(null);

        Assert.True(tile.IsSelected);
        Assert.True(Row(rows, "edge", BrowserDataKind.Cache).IsSelected);
        Assert.True(Row(rows, "edge", BrowserDataKind.WebsiteCache).IsSelected);
        Assert.False(Row(rows, "edge", BrowserDataKind.History).IsSelected);
        Assert.False(Row(rows, "edge", BrowserDataKind.Cookies).IsSelected);
        Assert.False(Row(rows, "edge", BrowserDataKind.Sessions).IsSelected);
        Assert.False(Row(rows, "edge", BrowserDataKind.Downloads).IsSelected);

        // The other browser's rows are untouched.
        Assert.All(group.BrowserTiles[1].Children, c => Assert.False(c.IsSelected));
        Assert.False(group.BrowserTiles[1].IsSelected);
    }

    [Fact]
    public void A_ticked_personal_data_row_makes_the_tile_box_indeterminate_and_a_click_clears_everything()
    {
        var (group, rows) = BuildGroup();
        var tile = group.BrowserTiles[0];

        tile.ToggleSelectionCommand.Execute(null);
        Row(rows, "edge", BrowserDataKind.Cookies).IsSelected = true;

        Assert.Null(tile.IsSelected);

        tile.ToggleSelectionCommand.Execute(null);

        Assert.False(tile.IsSelected);
        Assert.All(tile.Children, c => Assert.False(c.IsSelected));
    }

    [Fact]
    public void Only_a_personal_data_row_ticked_reads_as_indeterminate_and_a_click_ticks_the_caches()
    {
        var (group, rows) = BuildGroup();
        var tile = group.BrowserTiles[0];

        Row(rows, "edge", BrowserDataKind.History).IsSelected = true;

        Assert.Null(tile.IsSelected);

        tile.ToggleSelectionCommand.Execute(null);

        Assert.Null(tile.IsSelected);
        Assert.True(Row(rows, "edge", BrowserDataKind.Cache).IsSelected);
        Assert.True(Row(rows, "edge", BrowserDataKind.History).IsSelected);

        // All caches ticked now, plus a personal row: the next click clears the lot.
        tile.ToggleSelectionCommand.Execute(null);
        Assert.False(tile.IsSelected);
    }

    [Fact]
    public void Ticking_a_sub_row_updates_the_tile_and_unticking_it_takes_it_back()
    {
        var (group, rows) = BuildGroup();
        var tile = group.BrowserTiles[0];
        var changed = new List<string?>();
        tile.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var cache = Row(rows, "edge", BrowserDataKind.Cache);

        cache.IsSelected = true;

        // One harmless row of two: not "all", so in between.
        Assert.Null(tile.IsSelected);
        Assert.Contains(nameof(CleanupBrowserTileViewModel.IsSelected), changed);

        Row(rows, "edge", BrowserDataKind.WebsiteCache).IsSelected = true;
        Assert.True(tile.IsSelected);

        cache.IsSelected = false;
        Row(rows, "edge", BrowserDataKind.WebsiteCache).IsSelected = false;
        Assert.False(tile.IsSelected);
    }

    [Fact]
    public void The_tile_size_is_the_sum_of_its_sub_rows_and_the_chosen_size_counts_only_ticked_ones()
    {
        var (group, rows) = BuildGroup();
        var tile = group.BrowserTiles[0];
        Row(rows, "edge", BrowserDataKind.Cache).Bytes = 3 * 1024 * 1024;
        Row(rows, "edge", BrowserDataKind.History).Bytes = 1024 * 1024;
        Row(rows, "firefox", BrowserDataKind.Cache).Bytes = 50 * 1024 * 1024;

        Assert.Equal(4 * 1024 * 1024, tile.TotalBytes);
        Assert.Equal(50 * 1024 * 1024, group.BrowserTiles[1].TotalBytes);
        Assert.Equal(0, tile.SelectedBytes);

        Row(rows, "edge", BrowserDataKind.Cache).IsSelected = true;

        Assert.Equal(3 * 1024 * 1024, tile.SelectedBytes);
        Assert.Equal($"{ByteSize.Format(3 * 1024 * 1024)} / {ByteSize.Format(4 * 1024 * 1024)}", tile.ChosenSizeText);
    }

    [Fact]
    public void A_hidden_sub_row_is_left_alone_by_the_tile_box_and_a_tile_with_every_row_hidden_leaves_the_list()
    {
        var (group, rows) = BuildGroup();
        var tile = group.BrowserTiles[0];

        Row(rows, "edge", BrowserDataKind.Cache).IsVisibleUnderFilter = false;
        tile.ToggleSelectionCommand.Execute(null);

        Assert.False(Row(rows, "edge", BrowserDataKind.Cache).IsSelected);
        Assert.True(Row(rows, "edge", BrowserDataKind.WebsiteCache).IsSelected);

        foreach (var child in tile.Children)
            child.IsVisibleUnderFilter = false;

        group.RefreshFilter(filterActive: true);

        Assert.False(tile.IsVisibleUnderFilter);
        Assert.True(group.BrowserTiles[1].IsVisibleUnderFilter);
    }

    [Fact]
    public void A_run_reaching_a_sub_row_opens_its_tile_and_a_click_on_an_area_does_too()
    {
        var (group, rows) = BuildGroup();
        var tile = group.BrowserTiles[0];

        Assert.False(tile.IsExpanded);

        Row(rows, "edge", BrowserDataKind.Cache).IsWaiting = true;

        Assert.True(tile.IsExpanded);
        Assert.False(group.BrowserTiles[1].IsExpanded);
        Assert.Same(tile, group.TileOf(Row(rows, "edge", BrowserDataKind.Cookies)));
    }

    [Fact]
    public void The_edge_tile_shows_a_globe_and_a_browser_with_a_bundled_mark_shows_it()
    {
        var edge = Fake("edge", "Microsoft Edge", BrowserFamily.Chromium);
        var firefox = Fake("firefox", "Firefox", BrowserFamily.Firefox);

        Assert.False(new CleanupBrowserTileViewModel(edge, []).UsesBrandMark);
        Assert.True(new CleanupBrowserTileViewModel(firefox, []).UsesBrandMark);
    }
}
