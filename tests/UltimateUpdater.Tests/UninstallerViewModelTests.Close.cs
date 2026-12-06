namespace UltimateUpdater.Tests;

public partial class UninstallerViewModelTests
{
    [Fact]
    public async Task Escape_clears_the_search_first_and_does_not_close()
    {
        var (vm, _) = await LoadedAsync(Listing("Alpha"));
        Row(vm, "Alpha").IsSelected = true;
        vm.SearchText = "alpha";

        Assert.True(vm.TryClearSearchOnEscape());
        Assert.Empty(vm.SearchText);
        Assert.True(vm.HasSelection);
        Assert.False(vm.TryClearSearchOnEscape());
    }

    [Theory]
    [InlineData(false, 1, "1 program is ticked")]
    [InlineData(true, 2, "2 programs are ticked")]
    public async Task Escape_with_ticked_rows_asks_before_closing(bool answer, int count, string expectedStart)
    {
        var (vm, _) = await LoadedAsync(Listing("Alpha"), Listing("Beta"));
        foreach (var row in vm.AllRows.Take(count))
            row.IsSelected = true;

        var prompts = 0;
        vm.ConfirmCloseWithTicks = (question, closeLabel) =>
        {
            prompts++;
            Assert.StartsWith(expectedStart, question);
            Assert.Equal("Close", closeLabel);
            return answer;
        };

        Assert.False(vm.TryClearSearchOnEscape());
        Assert.Equal(answer, vm.CanCloseWindow());
        Assert.Equal(1, prompts);
        Assert.Equal(count, vm.SelectedCount);
    }

    [Fact]
    public async Task Escape_with_nothing_ticked_closes()
    {
        var (vm, _) = await LoadedAsync(Listing("Alpha"));
        vm.ConfirmCloseWithTicks = (_, _) => throw new InvalidOperationException("Nothing is ticked.");

        Assert.False(vm.TryClearSearchOnEscape());
        Assert.True(vm.CanCloseWindow());
    }

    [Fact]
    public async Task Closing_during_a_run_does_not_ask_or_stop_the_run()
    {
        var (vm, _) = await LoadedAsync(Listing("Alpha"));
        Row(vm, "Alpha").IsSelected = true;
        vm.IsRunning = true;
        vm.ConfirmCloseWithTicks = (_, _) => throw new InvalidOperationException("An uninstall is running.");

        Assert.True(vm.CanCloseWindow());
        Assert.True(vm.IsRunning);
    }
}
