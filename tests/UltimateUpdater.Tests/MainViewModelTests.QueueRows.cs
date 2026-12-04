using UltimateUpdater.Models;
using UltimateUpdater.Services.Install;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    /// <summary>Blocks the FIRST install it receives until the test releases it and records every item that
    /// reaches <c>InstallAsync</c>, so a test can prove which queued rows really ran and in what order.</summary>
    private sealed class FirstInstallGatedSource(string id = "gated-first-source") : IUpdateSource
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public List<string> Installed { get; } = [];

        public Task FirstStarted => _firstStarted.Task;

        public void Release() => _gate.TrySetResult();

        public string Id => id;

        public UpdateCategory Category => UpdateCategory.Software;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public IAsyncEnumerable<UpdateItem> ScanAsync(CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<UpdateItem>();

        public async Task InstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
        {
            lock (Installed)
                Installed.Add(item.Id);

            if (Interlocked.Increment(ref _calls) == 1)
            {
                _firstStarted.TrySetResult();
                await _gate.Task;
            }

            progress.Report(new InstallProgress { PercentComplete = 100, StatusText = item.Name });
        }
    }

    [Fact]
    public void A_row_queued_during_a_running_batch_can_be_removed_before_it_runs()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new FirstInstallGatedSource();
            var viewModel = Create(sources: [source]);
            var rows = new[] { "a", "b", "c", "d" }
                .Select(id => new UpdateRowViewModel(Item(id, id.ToUpperInvariant(), source.Id))).ToList();
            viewModel.Updates.AddRange(rows);

            InvokeEnqueueInstall(viewModel, [rows[0]]);
            Pump(source.FirstStarted.WaitAsync(TimeSpan.FromSeconds(10)));

            InvokeEnqueueInstall(viewModel, [rows[1], rows[2]]);
            InvokeEnqueueInstall(viewModel, [rows[3]]);
            Assert.Contains(rows[3], viewModel.QueueRows);

            viewModel.RemoveFromQueueCommand.Execute(rows[3]);

            Assert.DoesNotContain(rows[3], viewModel.QueueRows);
            Assert.Equal(RowInstallState.Idle, rows[3].InstallState);

            source.Release();
            Pump(WaitUntilAsync(() => !viewModel.IsInstalling, TimeSpan.FromSeconds(10)));

            Assert.Equal(["a", "b", "c"], source.Installed.OrderBy(id => id, StringComparer.Ordinal));
        });
    }

    /// <summary>A row the table folded two sources into queues both installations but shows one queue
    /// line; removing that line must take the hidden copy out of the queue too, not leave it to install
    /// on its own.</summary>
    [Fact]
    public void Removing_a_folded_row_from_the_queue_also_removes_its_hidden_copy()
    {
        WpfHarness.OnUiThread(() =>
        {
            // Both lanes busy, so the folded row's two copies wait in the queue instead of starting at once.
            var source = new FirstInstallGatedSource();
            var pip = new FirstInstallGatedSource("pip");
            var viewModel = Create(sources: [source, pip]);
            var first = new UpdateRowViewModel(Item("a", "A", source.Id));
            var pipBusy = new UpdateRowViewModel(Item("busy", "Busy", "pip"));
            var copies = new[] { new UpdateRowViewModel(Item("d", "D", source.Id)), new UpdateRowViewModel(Item("d", "D", "pip")) };
            viewModel.Updates.AddRange([first, pipBusy, .. copies]);

            InvokeEnqueueInstall(viewModel, [first, pipBusy]);
            Pump(source.FirstStarted.WaitAsync(TimeSpan.FromSeconds(10)));
            Pump(pip.FirstStarted.WaitAsync(TimeSpan.FromSeconds(10)));

            var shown = Assert.Single(viewModel.UpdatesView.Cast<UpdateRowViewModel>(), r => copies.Contains(r));
            var hidden = copies.Single(r => r != shown);
            InvokeEnqueueInstall(viewModel, [shown]);
            Assert.Equal(RowInstallState.Queued, hidden.InstallState);
            Assert.DoesNotContain(hidden, viewModel.QueueRows);

            viewModel.RemoveFromQueueCommand.Execute(shown);

            Assert.Equal(RowInstallState.Idle, shown.InstallState);
            Assert.Equal(RowInstallState.Idle, hidden.InstallState);

            source.Release();
            pip.Release();
            Pump(WaitUntilAsync(() => !viewModel.IsInstalling, TimeSpan.FromSeconds(10)));

            Assert.Equal(["a"], source.Installed);
            Assert.Equal(["busy"], pip.Installed);
            Assert.Equal(RowInstallState.Idle, hidden.InstallState);
        });
    }

    /// <summary>An admin batch goes to the elevated worker as a whole when it starts, so a row still waiting
    /// there is in neither the pending list nor the queue. Removing it must still take it off the queue (as a
    /// stop forwarded to the worker), and the worker's later "cancelled" answer must not bring it back.</summary>
    [Fact]
    public void A_row_already_handed_to_the_admin_job_can_still_be_removed_from_the_queue()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create(sources: []);
            var row = new UpdateRowViewModel(Item("pkg", "Pkg", "winget"));
            viewModel.Updates.Add(row);

            // The state the queue leaves such a row in: queued and shown, but held only by the worker's job.
            row.BeginInstall();
            viewModel.InstallBatch.Add(row);
            viewModel.QueueRows.Add(row);
            Assert.Equal(RowInstallState.Queued, row.InstallState);

            viewModel.RemoveFromQueueCommand.Execute(row);

            Assert.DoesNotContain(row, viewModel.QueueRows);
            Assert.DoesNotContain(row, viewModel.InstallBatch);
            Assert.Equal(RowInstallState.Idle, row.InstallState);

            viewModel.OnInstallStatusChanged(new InstallItemStatus("winget", "pkg", 0, "Waiting", null, null));
            viewModel.OnInstallStatusChanged(new InstallItemStatus("winget", "pkg", 100, null, null, null) { IsCancelled = true });
            Assert.Equal(RowInstallState.Idle, row.InstallState);

            // The watch ends with that answer: a later real report for the row shows again.
            viewModel.OnInstallStatusChanged(new InstallItemStatus("winget", "pkg", 100, null, true, null));
            Assert.Equal(RowInstallState.Succeeded, row.InstallState);
        });
    }

    /// <summary>A removed row whose install had already started shows its progress again; the answer to the stop
    /// that follows must then show as well, or the row would read "running" for good.</summary>
    [Fact]
    public void A_removed_row_that_had_already_started_shows_its_answer_to_the_stop()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create(sources: []);
            var row = new UpdateRowViewModel(Item("pkg", "Pkg", "winget"));
            viewModel.Updates.Add(row);

            row.BeginInstall();
            viewModel.InstallBatch.Add(row);
            viewModel.QueueRows.Add(row);
            viewModel.RemoveFromQueueCommand.Execute(row);

            viewModel.OnInstallStatusChanged(new InstallItemStatus("winget", "pkg", 40, "Installing", null, null));
            var frame = new System.Windows.Threading.DispatcherFrame();
            _ = Task.Delay(MainViewModel.InstallProgressFlushInterval * 3).ContinueWith(
                _ => frame.Continue = false, TaskScheduler.Default);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Assert.Equal(RowInstallState.Running, row.InstallState);

            viewModel.OnInstallStatusChanged(new InstallItemStatus("winget", "pkg", 100, null, null, null) { IsCancelled = true });
            Assert.NotEqual(RowInstallState.Running, row.InstallState);
        });
    }

    [Fact]
    public void Reordering_the_queue_panel_reorders_rows_that_are_still_pending()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new FirstInstallGatedSource();
            var viewModel = Create(sources: [source]);
            var rows = new[] { "a", "b", "c" }
                .Select(id => new UpdateRowViewModel(Item(id, id.ToUpperInvariant(), source.Id))).ToList();
            viewModel.Updates.AddRange(rows);

            InvokeEnqueueInstall(viewModel, [rows[0]]);
            Pump(source.FirstStarted.WaitAsync(TimeSpan.FromSeconds(10)));
            InvokeEnqueueInstall(viewModel, [rows[1], rows[2]]);

            var cIndex = viewModel.QueueRows.IndexOf(rows[2]);
            var bIndex = viewModel.QueueRows.IndexOf(rows[1]);
            viewModel.MoveQueueRow(cIndex, bIndex);

            source.Release();
            Pump(WaitUntilAsync(() => !viewModel.IsInstalling, TimeSpan.FromSeconds(10)));

            Assert.Equal(["a", "c", "b"], source.Installed);
        });
    }
}
