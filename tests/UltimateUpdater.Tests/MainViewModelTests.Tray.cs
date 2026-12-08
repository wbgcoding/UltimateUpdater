namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void The_tray_status_follows_the_rows_the_table_lists()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            var seen = new List<TrayStatus>();
            viewModel.TrayStatusChanged += seen.Add;

            Assert.Equal(TrayStatus.NotChecked, viewModel.CurrentTrayStatus());

            var rows = AddRows(viewModel,
                Item("Mozilla.Firefox", "Mozilla Firefox", "winget"),
                Item("KB5041585", "Security update", "windowsupdate", critical: true),
                Item("eslint", "eslint", "npm"));

            Assert.Equal(new TrayStatus(true, 3, 1), viewModel.CurrentTrayStatus());

            // An ignored row is no update the table lists, so the tray does not count it either.
            rows[2].IsSelected = true;
            viewModel.IgnoreSelectedCommand.Execute(null);
            Assert.Equal(new TrayStatus(true, 2, 1), viewModel.CurrentTrayStatus());
            Assert.Equal(new TrayStatus(true, 2, 1), seen[^1]);
        });
    }
}
