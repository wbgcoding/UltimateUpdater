using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    /// <summary>A finished batch says its result once, important, so a screen reader never drops it; progress notes before it are plain.</summary>
    [Fact]
    public void Install_end_raises_one_important_announcement()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new InstantSource();
            var viewModel = Create([source]);
            var rows = new[] { "a", "b", "c" }
                .Select(id => new UpdateRowViewModel(Item(id, id.ToUpperInvariant(), source.Id)))
                .ToList();
            viewModel.Updates.AddRange(rows);

            var heard = new List<(string Text, bool Important)>();
            viewModel.Announcement += (text, important) => heard.Add((text, important));

            InvokeEnqueueInstall(viewModel, rows);
            for (var i = 0; i < 40 && (viewModel.IsInstalling || rows.Any(r => r.InstallState is RowInstallState.Queued or RowInstallState.Running)); i++)
                DrainDispatcher();

            Assert.All(rows, r => Assert.Equal(RowInstallState.Succeeded, r.InstallState));
            var important = Assert.Single(heard, h => h.Important);
            Assert.Equal(string.Format(LocalizationService.Instance["AnnounceInstallFinished"], 3, 0), important.Text);
            Assert.Equal(important, heard[^1]);
        });
    }
}
