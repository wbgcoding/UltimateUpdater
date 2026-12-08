using System.Windows.Data;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static MainViewModel CreateScannedForGrouping()
    {
        var viewModel = Create([
            new OneShotSource("winget", Item("git", "Git", "winget"), Item("vlc", "VLC", "winget")),
            new OneShotSource("npm", Item("eslint", "eslint", "npm")),
        ]);
        Pump(viewModel.ScanCommand.ExecuteAsync(null));
        return viewModel;
    }

    private static string[] GroupNames(MainViewModel viewModel) =>
        viewModel.UpdatesView.Groups!.Cast<CollectionViewGroup>().Select(g => (string)g.Name).ToArray();

    [Fact]
    public void Group_by_source_uses_source_names()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateScannedForGrouping();
            Assert.Equal("category", viewModel.GroupBy);
            Assert.DoesNotContain(SourceNames.Display("npm"), GroupNames(viewModel));

            viewModel.SetGroupByCommand.Execute("source");

            Assert.Equal("source", viewModel.GroupBy);
            Assert.True(viewModel.IsGroupedBySource);
            Assert.False(viewModel.IsGroupedByCategory);
            Assert.Equal([SourceNames.Display("npm"), SourceNames.Display("winget")], GroupNames(viewModel));

            var groups = viewModel.UpdatesView.Groups!.Cast<CollectionViewGroup>().ToList();
            Assert.Equal(2, groups.Single(g => (string)g.Name == SourceNames.Display("winget")).ItemCount);
            Assert.Equal(1, groups.Single(g => (string)g.Name == SourceNames.Display("npm")).ItemCount);

            viewModel.SetGroupByCommand.Execute("category");

            Assert.Equal("category", viewModel.GroupBy);
            Assert.DoesNotContain(SourceNames.Display("npm"), GroupNames(viewModel));
        });
    }

    [Fact]
    public void Choice_persists()
    {
        WpfHarness.OnUiThread(() =>
        {
            var settings = NewSettings(out _);
            var viewModel = BuildOver(settings, []);
            Assert.Equal("category", viewModel.GroupBy);

            viewModel.SetGroupByCommand.Execute("source");
            Assert.Equal("source", settings.Current.Ui.GroupBy);

            var reopened = BuildOver(settings, []);
            Assert.Equal("source", reopened.GroupBy);
            Assert.True(reopened.IsGroupedBySource);

            // A value a hand-edited file could hold falls back to the default.
            settings.Current.Ui.GroupBy = "sideways";
            Assert.Equal("category", BuildOver(settings, []).GroupBy);
        });
    }

    [Fact]
    public void Collapsed_state_is_kept_per_mode()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateScannedForGrouping();
            string KeyOf(string name) => viewModel.StableGroupKey(
                viewModel.UpdatesView.Groups!.Cast<CollectionViewGroup>().Single(g => (string)g.Name == name))!;

            var categoryKey = viewModel.StableGroupKey(viewModel.UpdatesView.Groups!.Cast<CollectionViewGroup>().First())!;
            viewModel.SetGroupExpanded(categoryKey, false);
            Assert.False(viewModel.IsGroupExpanded(categoryKey));

            viewModel.SetGroupByCommand.Execute("source");
            var sourceKey = KeyOf(SourceNames.Display("winget"));
            Assert.Equal("winget", sourceKey);
            Assert.True(viewModel.IsGroupExpanded(sourceKey));
            Assert.True(viewModel.IsGroupExpanded(categoryKey));
            viewModel.SetGroupExpanded(sourceKey, false);
            Assert.False(viewModel.IsGroupExpanded(sourceKey));

            viewModel.SetGroupByCommand.Execute("category");
            Assert.False(viewModel.IsGroupExpanded(categoryKey));
            Assert.True(viewModel.IsGroupExpanded(sourceKey));

            viewModel.SetGroupByCommand.Execute("source");
            Assert.False(viewModel.IsGroupExpanded(sourceKey));
        });
    }
}
