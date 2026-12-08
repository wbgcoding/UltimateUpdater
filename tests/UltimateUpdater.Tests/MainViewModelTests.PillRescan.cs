namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Rescan_from_pill_runs_only_that_source()
    {
        WpfHarness.OnUiThread(() =>
        {
            var winget = new CountingSource("winget", Item("git", "Git", "winget"));
            var npm = new CountingSource("npm", Item("eslint", "eslint", "npm"));
            var viewModel = Create([winget, npm]);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            var wingetScans = winget.Scans;
            var npmScans = npm.Scans;

            Assert.True(viewModel.RescanSourceCommand.CanExecute("npm"));
            Pump(viewModel.RescanSourceCommand.ExecuteAsync("npm"));

            Assert.Equal(npmScans + 1, npm.Scans);
            Assert.Equal(wingetScans, winget.Scans);
            Assert.False(viewModel.IsScanning);
            Assert.Contains(viewModel.Updates, r => r.Item.SourceId == "npm");
        });
    }

    [Fact]
    public void Rescan_disabled_while_scanning()
    {
        WpfHarness.OnUiThread(() =>
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var viewModel = Create([
                new CountingSource("winget", Item("git", "Git", "winget")) { Gate = gate },
                new CountingSource("npm", Item("eslint", "eslint", "npm")),
            ]);
            try
            {
                var changes = 0;
                viewModel.RescanSourceCommand.CanExecuteChanged += (_, _) => changes++;

                Assert.True(viewModel.RescanSourceCommand.CanExecute("npm"));
                var scan = viewModel.ScanCommand.ExecuteAsync(null);
                WaitUntil(() => viewModel.IsScanning);

                Assert.False(viewModel.RescanSourceCommand.CanExecute("npm"));
                Assert.True(changes > 0);

                gate.SetResult();
                Pump(scan);

                Assert.True(viewModel.RescanSourceCommand.CanExecute("npm"));
                // A switched-off source has nothing to check.
                viewModel.ToggleSourceCommand.Execute("npm");
                Assert.False(viewModel.RescanSourceCommand.CanExecute("npm"));
            }
            finally
            {
                gate.TrySetResult();
            }
        });
    }
}
