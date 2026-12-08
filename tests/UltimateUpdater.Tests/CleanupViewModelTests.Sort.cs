using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private static CleanupEntry EntryOf(string name, long bytes, int ageDays) =>
        new($@"C:\Fake\{name}", name, bytes, 1, DateTimeOffset.UtcNow.AddDays(-ageDays), DateTimeOffset.UtcNow, CleanupEntryType.Cache);

    private static List<string> Order(CleanupItemViewModel item) =>
        item.EntriesView.Cast<CleanupEntryViewModel>().Select(e => e.DisplayName).ToList();

    [Fact]
    public void Detail_sort_applies_to_every_entry_list_and_is_remembered()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        var rows = new[] { Find(viewModel, "thumbnail-cache"), Find(viewModel, "shader-cache") };
        foreach (var row in rows)
            row.SetEntries([EntryOf("b-mid", 50, 400), EntryOf("c-big", 90, 5), EntryOf("a-old", 10, 1)]);

        // The resting order is by size, largest first.
        Assert.Equal(CleanupSortMode.SizeDescending, viewModel.DetailSort);
        Assert.All(rows, row => Assert.Equal(["c-big", "b-mid", "a-old"], Order(row)));

        viewModel.SortDetailsByCommand.Execute("Name");
        Assert.All(rows, row => Assert.Equal(["a-old", "b-mid", "c-big"], Order(row)));
        Assert.True(viewModel.IsSortedByName);

        viewModel.SortDetailsByCommand.Execute("AgeOldestFirst");
        Assert.All(rows, row => Assert.Equal(["b-mid", "c-big", "a-old"], Order(row)));
        Assert.True(viewModel.IsSortedByAge);

        // Every row got it, also the ones that hold no entries yet: a later scan fills them in that order.
        Assert.All(viewModel.Items, item => Assert.Single(item.EntriesView.SortDescriptions));
        Assert.Equal(nameof(CleanupSortMode.AgeOldestFirst), settings.Current.CleanupDetailSort);

        // A new window on the same settings starts with the remembered order.
        var reopened = Create(settings);
        Assert.Equal(CleanupSortMode.AgeOldestFirst, reopened.DetailSort);
        Assert.All(reopened.Items, item => Assert.Single(item.EntriesView.SortDescriptions));
        var again = Find(reopened, "thumbnail-cache");
        again.SetEntries([EntryOf("z-new", 5, 1), EntryOf("y-old", 5, 300)]);
        Assert.Equal(["y-old", "z-new"], Order(again));
    }

    [Fact]
    public void An_unknown_saved_sort_falls_back_to_size()
    {
        var settings = CreateSettings();
        settings.Current.CleanupDetailSort = "no-such-mode";

        var viewModel = Create(settings);

        Assert.Equal(CleanupSortMode.SizeDescending, viewModel.DetailSort);
    }

    [Fact]
    public void Areas_by_size_orders_items_inside_each_group()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        var group = viewModel.Groups.First(g => g.Items.Count >= 3);
        var catalogueOrder = group.Items.ToList();
        for (var i = 0; i < catalogueOrder.Count; i++)
            catalogueOrder[i].Bytes = (i % 2 == 0 ? 1 : 100) * (i + 1);

        Assert.Equal(catalogueOrder, group.ItemsView.Cast<CleanupItemViewModel>().ToList());

        viewModel.SortAreasBySize = true;

        var sorted = group.ItemsView.Cast<CleanupItemViewModel>().ToList();
        Assert.Equal(catalogueOrder.OrderByDescending(i => i.Bytes).Select(i => i.Target.Id), sorted.Select(i => i.Target.Id));
        Assert.True(settings.Current.SortAreasBySize);

        // The sections keep their order, and a size that arrives later moves its row.
        Assert.Equal(CleanupGroups.Order.Where(k => viewModel.Groups.Any(g => g.Key == k)), viewModel.Groups.Select(g => g.Key));
        var last = sorted[^1];
        last.Bytes = 1_000_000_000;
        Assert.Same(last, group.ItemsView.Cast<CleanupItemViewModel>().First());

        viewModel.SortAreasBySize = false;
        Assert.Equal(catalogueOrder, group.ItemsView.Cast<CleanupItemViewModel>().ToList());
    }
}
