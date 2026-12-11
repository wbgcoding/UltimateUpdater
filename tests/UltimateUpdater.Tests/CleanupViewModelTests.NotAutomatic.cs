using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    /// <summary>The marker is the headless rule, row by row; a custom task runs on its own schedule and is never marked.</summary>
    [Fact]
    public void Not_automatic_follows_the_headless_rule()
    {
        var (viewModel, store, _, _) = CreateWithCustomTasks();
        Assert.Null(store.Save(NewCustomTask("Old downloads", @"D:\Downloads")));
        WpfHarness.DrainViewModelDispatcher();

        Assert.NotEmpty(viewModel.Items);
        foreach (var item in viewModel.Items)
        {
            var expected = item.Target.Kind != CleanupKind.CustomTask && !CleanupHeadlessRules.AllowsUnattended(item.Target);
            Assert.True(expected == item.NotAutomatic, $"{item.Target.Id}: NotAutomatic must be {expected}");
        }

        // The catalogue holds both kinds, so the test cannot pass by accident.
        Assert.Contains(viewModel.Items, i => i.NotAutomatic);
        Assert.Contains(viewModel.Items, i => !i.NotAutomatic);
        Assert.Contains(viewModel.Items, i => i.IsCustomTask && !i.NotAutomatic);
    }

    [Fact]
    public void The_detail_line_shows_only_on_a_ticked_manual_only_row()
    {
        var (viewModel, _, _, _) = CreateWithCustomTasks();
        var manual = viewModel.Items.First(i => i.NotAutomatic);
        var automatic = viewModel.Items.First(i => !i.NotAutomatic);

        manual.IsSelected = true;
        automatic.IsSelected = true;
        Assert.True(manual.ShowsNotAutomaticDetail);
        Assert.False(automatic.ShowsNotAutomaticDetail);

        manual.IsSelected = false;
        Assert.False(manual.ShowsNotAutomaticDetail);
    }
}
