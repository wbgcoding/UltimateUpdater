using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

public partial class UninstallerViewModelTests
{
    private static readonly DateTime OlderUse = new(2025, 2, 14, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime NewerUse = OlderUse.AddMonths(1);

    [Fact]
    public async Task Usage_data_fills_the_last_used_value_of_each_row()
    {
        var (vm, used) = await LoadLastUsedRowsAsync();

        Assert.Equal(OlderUse, Row(vm, "Zebra").LastUsedUtc);
        Assert.Equal(NewerUse, Row(vm, "Beta").LastUsedUtc);
        Assert.Equal(OlderUse.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture), Row(vm, "Zebra").LastUsedText);
        Assert.Null(Row(vm, "Alpha").LastUsedUtc);
        Assert.Equal("unknown", Row(vm, "Alpha").LastUsedText);

        // A later read can lose data for a row that stays in the list.
        used.Remove(Row(vm, "Zebra").Entry.Key);
        await vm.ReloadCommand.ExecuteAsync(null);
        await vm.SuggestionsReady.WaitAsync(Patience);

        Assert.Null(Row(vm, "Zebra").LastUsedUtc);
        Assert.Equal("unknown", Row(vm, "Zebra").LastUsedText);
    }

    [Fact]
    public async Task Sorting_by_last_used_puts_the_longest_unused_first_and_unknown_last_in_both_directions()
    {
        var (vm, _) = await LoadLastUsedRowsAsync();

        vm.SortByCommand.Execute("lastused");
        Assert.Equal(["Zebra", "Beta", "Alpha"], vm.Sections[0].Rows.Select(row => row.Name));

        vm.SortByCommand.Execute("lastused");
        Assert.Equal(["Beta", "Zebra", "Alpha"], vm.Sections[0].Rows.Select(row => row.Name));
    }

    [Fact]
    public async Task A_usage_read_that_finishes_after_a_sort_by_last_used_reorders_the_list()
    {
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (vm, _) = await LoadLastUsedRowsAsync(releaseRead.Task);
        try
        {
            vm.SortByCommand.Execute("lastused");
            Assert.Equal(["Alpha", "Beta", "Zebra"], vm.Sections[0].Rows.Select(row => row.Name));
        }
        finally
        {
            releaseRead.SetResult();
            await vm.SuggestionsReady.WaitAsync(Patience);
        }

        Assert.Equal(["Zebra", "Beta", "Alpha"], vm.Sections[0].Rows.Select(row => row.Name));
    }

    private static async Task<(UninstallerViewModel ViewModel, Dictionary<string, DateTime> Used)> LoadLastUsedRowsAsync(Task? readGate = null)
    {
        LocalizationService.Instance.Apply("en");
        var older = Listing("Zebra");
        var newer = Listing("Beta");
        var used = new Dictionary<string, DateTime>
        {
            [older.Entry.Key] = OlderUse,
            [newer.Entry.Key] = NewerUse,
        };
        var vm = new UninstallerViewModel(new FakeBackend(older, newer, Listing("Alpha")), new LoggingService())
        {
            PostToUi = action => action(),
            UsageReader = (_, _) =>
            {
                readGate?.WaitAsync(Patience).GetAwaiter().GetResult();
                return used;
            },
        };
        await vm.LoadAsync();
        if (readGate is null)
            await vm.SuggestionsReady.WaitAsync(Patience);

        return (vm, used);
    }
}
