using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static HistoryEntry FailedInstallEntry(string sourceId, string itemId, string toVersion) => new()
    {
        Timestamp = DateTimeOffset.Now, SourceId = sourceId, ItemId = itemId, Name = itemId,
        FromVersion = "1.0", ToVersion = toVersion, Success = false, Error = "failed",
    };

    /// <summary>The history's "Try again" is offered only while the update is still in the table for the same target version and the row accepts an install.</summary>
    [Fact]
    public void Try_again_visible_only_while_the_row_exists()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new InstantSource();
            var viewModel = Create([source]);
            var row = new UpdateRowViewModel(Item("Vendor.App", "App", source.Id)); // lists 2.0
            viewModel.Updates.Add(row);

            Assert.Same(row, viewModel.FindRowForHistory(FailedInstallEntry(source.Id, "Vendor.App", "2.0")));
            Assert.Null(viewModel.FindRowForHistory(FailedInstallEntry(source.Id, "Vendor.App", "1.5")));   // another target version
            Assert.Null(viewModel.FindRowForHistory(FailedInstallEntry(source.Id, "Other.App", "2.0")));    // no such row
            Assert.Null(viewModel.FindRowForHistory(FailedInstallEntry("elsewhere", "Vendor.App", "2.0")));  // another source

            var rollback = FailedInstallEntry(source.Id, "Vendor.App", "2.0");
            rollback.IsRollback = true;
            Assert.Null(viewModel.FindRowForHistory(rollback));

            viewModel.Updates.Remove(row);
            Assert.Null(viewModel.FindRowForHistory(FailedInstallEntry(source.Id, "Vendor.App", "2.0")));
        });
    }

    /// <summary>Clicking queues that row alone with its normal install, ticks nothing else, and asks for the main window.</summary>
    [Fact]
    public void Try_again_queues_the_row()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new InstantSource();
            var viewModel = Create([source]);
            var row = new UpdateRowViewModel(Item("Vendor.App", "App", source.Id));
            var bystander = new UpdateRowViewModel(Item("Other.App", "Other", source.Id));
            viewModel.Updates.Add(row);
            viewModel.Updates.Add(bystander);
            var opened = 0;
            viewModel.OpenAppRequested += () => opened++;

            var history = new HistoryViewModel(
                [FailedInstallEntry(source.Id, "Vendor.App", "2.0")], null, null, null, null, null,
                findRow: viewModel.FindRowForHistory, onTryAgain: viewModel.TryAgainFromHistory);
            var historyRow = history.Entries.Single();
            Assert.True(historyRow.CanTryAgain);

            var stateBeforeCall = row.InstallState;
            historyRow.TryAgainCommand.Execute(null);
            Pump(WaitForRowToSettleAsync(row, stateBeforeCall));

            Assert.Equal(RowInstallState.Succeeded, row.InstallState);
            Assert.Equal(RowInstallState.Idle, bystander.InstallState);
            Assert.False(bystander.IsSelected);
            Assert.Equal(1, opened);
        });
    }
}
