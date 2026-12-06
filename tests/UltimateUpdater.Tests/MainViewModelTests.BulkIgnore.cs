using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static List<UpdateRowViewModel> OnScreen(MainViewModel viewModel) =>
        viewModel.UpdatesView.Cast<UpdateRowViewModel>().ToList();

    [Fact]
    public void Ignore_selected_saves_once_and_hides_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = FiveRows();
            var changes = 0;
            viewModel.IgnoreMarksChanged += () => changes++;

            foreach (var row in rows.Take(3))
                row.IsSelected = true;

            viewModel.IgnoreSelectedCommand.Execute(null);

            Assert.Equal(1, changes);
            Assert.All(rows.Take(3), row => Assert.True(row.IsIgnored));
            Assert.All(rows.Take(3), row => Assert.False(row.IsSelected));
            Assert.Equal(rows.Skip(3), OnScreen(viewModel));
            Assert.False(viewModel.HasSelection);
        });
    }

    [Fact]
    public void Snooze_selected_sets_every_row()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, rows) = FiveRows();
            rows[0].IsSelected = true;
            rows[2].IsSelected = true;

            viewModel.SnoozeSelectedCommand.Execute("week");

            Assert.All(new[] { rows[0], rows[2] }, row =>
            {
                Assert.True(row.IsSnoozed);
                Assert.InRange(row.SnoozedUntil!.Value - DateTimeOffset.UtcNow, TimeSpan.FromDays(6.9), TimeSpan.FromDays(7.1));
                Assert.False(row.IsSelected);
            });
            Assert.False(rows[1].IsSnoozed);
            Assert.Equal(new[] { rows[1], rows[3], rows[4] }, OnScreen(viewModel));
        });
    }

    [Fact]
    public void Manual_rows_are_ignored_as_whole_packages()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            var rows = AddRows(viewModel,
                Item("a", "Alpha", "npm"),
                Item("b", "Bravo", "npm") with { AvailableVersion = "" });

            // A row without an offered version has no per-version key: like the single ignore, the
            // bulk action ignores it as a whole package (a manual-open row is never ticked on screen).
            rows[0].IsSelected = true;
            rows[1].IsSelected = true;

            viewModel.IgnoreSelectedCommand.Execute(null);

            Assert.True(rows[0].IsIgnored);
            Assert.False(rows[0].IsIgnoredAllVersions);
            Assert.True(rows[1].IsIgnored);
            Assert.True(rows[1].IsIgnoredAllVersions);
        });
    }
}
