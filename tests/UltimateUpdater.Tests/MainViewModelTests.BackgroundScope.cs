using System.Collections.Concurrent;
using System.Reflection;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>Only the rows of an automatic run are marked as background work; a row the user installs is never throttled, even while an automatic install loop is alive.</summary>
public partial class MainViewModelTests
{
    /// <summary>Records whether <see cref="BackgroundScope"/> was active while each item installed; the item named <c>hold</c> waits for <see cref="Release"/>.</summary>
    private sealed class ScopeProbeSource(string id) : IUpdateSource
    {
        public ConcurrentDictionary<string, bool> Seen { get; } = new();

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => id;

        public UpdateCategory Category => UpdateCategory.Software;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public IAsyncEnumerable<UpdateItem> ScanAsync(CancellationToken cancellationToken) => AsyncEnumerable.Empty<UpdateItem>();

        public async Task InstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
        {
            Seen[item.Id] = BackgroundScope.IsActive;
            if (item.Id == "hold")
                await Release.Task.WaitAsync(cancellationToken);
        }
    }

    private static void InvokeEnqueueInstallCore(MainViewModel viewModel, IReadOnlyList<UpdateRowViewModel> rows, bool automaticRun)
    {
        var method = typeof(MainViewModel).GetMethod("EnqueueInstallCoreAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Pump((Task)method.Invoke(viewModel, [rows, automaticRun])!);
    }

    [Fact]
    public void A_row_the_user_installs_is_not_background_work_while_an_automatic_install_loop_is_alive()
    {
        WpfHarness.OnUiThread(() =>
        {
            var automaticSource = new ScopeProbeSource("probe-auto");
            var manualSource = new ScopeProbeSource("probe-manual");
            var viewModel = Create(sources: [automaticSource, manualSource]);
            var automatic = new UpdateRowViewModel(Item("hold", "Held", automaticSource.Id));
            var manual = new UpdateRowViewModel(Item("by-hand", "By hand", manualSource.Id));
            viewModel.Updates.AddRange([automatic, manual]);

            using (BackgroundScope.Enter())
                InvokeEnqueueInstallCore(viewModel, [automatic], automaticRun: true);

            Pump(WaitUntilAsync(() => automaticSource.Seen.ContainsKey("hold"), TimeSpan.FromSeconds(20)));

            // The loop of the automatic run is still going (its row is held); this click only wakes it.
            InvokeEnqueueInstall(viewModel, [manual]);
            Pump(WaitUntilAsync(() => manualSource.Seen.ContainsKey("by-hand"), TimeSpan.FromSeconds(20)));
            automaticSource.Release.TrySetResult();

            Assert.True(automaticSource.Seen["hold"]);
            Assert.False(manualSource.Seen["by-hand"]);
        });
    }

    [Fact]
    public void A_row_installed_from_inside_a_background_scope_by_the_user_is_not_background_work()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new ScopeProbeSource("probe-ask");
            var viewModel = Create(sources: [source]);
            var row = new UpdateRowViewModel(Item("asked", "Asked", source.Id));
            viewModel.Updates.AddRange([row]);

            // The ask-mode "Install now": the answer arrives while the run's scope is still entered.
            using (BackgroundScope.Enter())
                InvokeEnqueueInstall(viewModel, [row]);

            Pump(WaitUntilAsync(() => source.Seen.ContainsKey("asked"), TimeSpan.FromSeconds(20)));
            Assert.False(source.Seen["asked"]);
        });
    }
}
