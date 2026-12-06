using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static UpdateItem CriticalItem(string id, string installed, string available) => new()
    {
        Id = id,
        SourceId = "npm",
        Category = UpdateCategory.Software,
        Name = id,
        InstalledVersion = installed,
        AvailableVersion = available,
        IsCritical = true,
    };

    /// <summary>A jump to a new main version changes more than usual, so the critical rule must not tick it on its own.</summary>
    [Fact]
    public void Major_jump_is_not_preselected()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new OneShotSource("npm",
                CriticalItem("jumper", "3.9", "4.0"),
                CriticalItem("stepper", "3.9", "3.10"));
            var viewModel = Create(sources: [source]);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));

            Assert.False(viewModel.Updates.Single(u => u.Name == "jumper").IsSelected);
            Assert.True(viewModel.Updates.Single(u => u.Name == "stepper").IsSelected);
        });
    }
}
