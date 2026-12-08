using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    /// <summary>Settings that open every section at start, the way a user who left them all open would find them.</summary>
    private static SettingsService CreateSettingsWithEverySectionOpen()
    {
        var settings = CreateSettings();
        foreach (var key in Enum.GetValues<CleanupGroupKey>())
            settings.Current.CleanupExpandedGroups.Add(key.ToString());
        return settings;
    }

    private static List<CleanupItemViewModel> Shown(CleanupViewModel viewModel, CleanupGroupViewModel group) =>
        group.Items.Where(i => i.Target.DefaultVisible || viewModel.ShowAllCategories).ToList();

    private static bool FoundNothingEverywhere(CleanupViewModel viewModel, CleanupGroupViewModel group)
    {
        var shown = Shown(viewModel, group);
        return shown.Count > 0 && shown.All(i => i.ShowsNothingFound && !viewModel.WillSkipForMissingAdmin(i));
    }

    [Fact]
    public async Task Empty_groups_collapse_after_the_scan()
    {
        var settings = CreateSettingsWithEverySectionOpen();
        var viewModel = Create(settings, service: new InstantCleanupService(new LoggingService()));
        Assert.All(viewModel.Groups.Where(g => Shown(viewModel, g).Count > 0), g => Assert.True(g.IsExpanded, g.Key.ToString()));

        await viewModel.StartScanAsync();

        var empty = viewModel.Groups.Where(g => FoundNothingEverywhere(viewModel, g)).ToList();
        Assert.NotEmpty(empty);
        Assert.All(empty, g => Assert.False(g.IsExpanded, g.Key.ToString()));

        // The change is the scan's own: the saved open sections stay as the user left them.
        Assert.Equal(Enum.GetValues<CleanupGroupKey>().Length, settings.Current.CleanupExpandedGroups.Count);
    }

    [Fact]
    public async Task A_group_still_measuring_or_needing_admin_stays_open()
    {
        var viewModel = Create(CreateSettingsWithEverySectionOpen(), service: new InstantCleanupService(new LoggingService()));

        await viewModel.StartScanAsync();

        var unsure = viewModel.Groups
            .Where(g => Shown(viewModel, g).Any(i => i.HasUnknownSize || viewModel.WillSkipForMissingAdmin(i)))
            .ToList();
        Assert.NotEmpty(unsure);
        Assert.All(unsure, g => Assert.True(g.IsExpanded, g.Key.ToString()));
    }

    [Fact]
    public async Task A_group_the_user_opened_stays_open_after_a_rescan()
    {
        var viewModel = Create(CreateSettingsWithEverySectionOpen(), service: new InstantCleanupService(new LoggingService()));
        await viewModel.StartScanAsync();
        var empty = viewModel.Groups.First(g => FoundNothingEverywhere(viewModel, g));
        Assert.False(empty.IsExpanded);

        empty.IsExpanded = true;
        await viewModel.StartScanAsync();

        Assert.True(empty.IsExpanded);
        Assert.All(
            viewModel.Groups.Where(g => g != empty && FoundNothingEverywhere(viewModel, g)),
            g => Assert.False(g.IsExpanded, g.Key.ToString()));

        // Closing it again hands it back to the scan.
        empty.IsExpanded = false;
        empty.IsExpanded = true;
        empty.IsExpanded = false;
        await viewModel.StartScanAsync();
        Assert.False(empty.IsExpanded);
    }
}
