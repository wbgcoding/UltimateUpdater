using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    [Fact]
    public void ShowArea_expands_group_and_details_and_requests_a_scroll()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        var item = Find(viewModel, "thumbnail-cache");
        var group = viewModel.Groups.Single(g => g.Items.Contains(item));
        group.IsExpanded = false;
        item.IsDetailsExpanded = false;
        var requested = new List<string>();
        viewModel.ScrollToItemRequested += (_, id) => requested.Add(id);

        viewModel.ShowAreaCommand.Execute(item.Target.Id);

        Assert.True(group.IsExpanded);
        Assert.True(item.IsDetailsExpanded);
        Assert.Equal([item.Target.Id], requested);
    }

    [Fact]
    public void ShowArea_ignores_an_unknown_target()
    {
        var viewModel = Create(CreateSettings());
        var requested = 0;
        viewModel.ScrollToItemRequested += (_, _) => requested++;

        viewModel.ShowAreaCommand.Execute("no-such-target");
        viewModel.ShowAreaCommand.Execute(null);

        Assert.Equal(0, requested);
    }
}
