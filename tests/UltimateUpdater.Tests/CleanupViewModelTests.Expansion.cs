using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    [Fact]
    public void Expanded_groups_are_remembered_across_view_models()
    {
        var settings = CreateSettings();
        var first = Create(settings);
        Assert.All(first.Groups, g => Assert.False(g.IsExpanded));

        first.Groups[1].IsExpanded = true;
        first.Groups[2].IsExpanded = true;
        first.Groups[1].IsExpanded = false;

        Assert.Equal([first.Groups[2].Key.ToString()], settings.Current.CleanupExpandedGroups);

        var second = Create(settings);
        Assert.Equal([first.Groups[2].Key], second.Groups.Where(g => g.IsExpanded).Select(g => g.Key));
    }

    [Fact]
    public void A_saved_group_name_that_no_longer_exists_is_ignored_and_dropped_on_the_next_change()
    {
        var settings = CreateSettings();
        settings.Current.CleanupExpandedGroups.Add("NoSuchGroup");

        var viewModel = Create(settings);
        Assert.All(viewModel.Groups, g => Assert.False(g.IsExpanded));

        viewModel.Groups[0].IsExpanded = true;

        Assert.Equal([viewModel.Groups[0].Key.ToString()], settings.Current.CleanupExpandedGroups);
    }

    [Fact]
    public void ExpandAll_and_CollapseAll_open_and_close_every_section_on_screen_and_are_remembered()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        var onScreen = viewModel.Groups.Where(g => g.Items.Any(i => i.Target.DefaultVisible)).ToList();
        Assert.NotEmpty(onScreen);

        viewModel.ExpandAllCommand.Execute(null);

        Assert.All(onScreen, g => Assert.True(g.IsExpanded, g.Key.ToString()));
        Assert.Equal(onScreen.Select(g => g.Key.ToString()), settings.Current.CleanupExpandedGroups);

        viewModel.CollapseAllCommand.Execute(null);

        Assert.All(viewModel.Groups, g => Assert.False(g.IsExpanded, g.Key.ToString()));
        Assert.Empty(settings.Current.CleanupExpandedGroups);
    }

    [Fact]
    public void The_toggle_opens_every_section_while_one_is_closed_and_closes_them_once_all_are_open()
    {
        var viewModel = Create(CreateSettings());
        Assert.True(viewModel.AnyGroupCollapsed);

        viewModel.ToggleAllGroupsCommand.Execute(null);
        Assert.False(viewModel.AnyGroupCollapsed);

        viewModel.Groups.First(g => g.IsExpanded).IsExpanded = false;
        Assert.True(viewModel.AnyGroupCollapsed);

        viewModel.ToggleAllGroupsCommand.Execute(null);
        Assert.False(viewModel.AnyGroupCollapsed);

        viewModel.ToggleAllGroupsCommand.Execute(null);
        Assert.True(viewModel.AnyGroupCollapsed);
        Assert.All(viewModel.Groups, g => Assert.False(g.IsExpanded, g.Key.ToString()));
    }
}
