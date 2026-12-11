using System.IO;
using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>A past run's area unfolds to the largest folders it removed: header in the chosen language, one line per
    /// folder, every size ending on one right edge.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void CleanupHistoryWindow_lists_the_largest_removed_folders(string language)
    {
        string? header = null;
        List<string> paths = [];
        List<double> rightEdges = [];

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var history = new CleanupHistoryService(logging, Path.Combine(Path.GetTempPath(), $"wu-test-cleanup-history-{Guid.NewGuid():N}.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings, history: history);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            var row = new CleanupHistoryRowViewModel(new CleanupHistoryEntry
            {
                Timestamp = new DateTimeOffset(2026, 8, 7, 21, 40, 0, TimeSpan.Zero),
                FreedBytes = 3_000_000_000,
                Areas =
                [
                    new CleanupHistoryArea
                    {
                        Id = "user-temp", TitleKey = "CleanupUserTemp", FreedBytes = 3_000_000_000,
                        TopRemovedFolders =
                        [
                            new CleanupHistoryFolder("C:/Users/Someone/AppData/Local/Temp/installer-cache", 2_000_000_000),
                            new CleanupHistoryFolder("C:/Users/Someone/AppData/Local/Temp/a", 900_000),
                            new CleanupHistoryFolder("C:/Users/Someone/AppData/Local/Temp/b", 12_000),
                        ],
                    },
                ],
            })
            {
                IsExpanded = true,
            };
            viewModel.History.Add(row);

            var window = new CleanupHistoryWindow(viewModel);
            var root = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"cleanup-history-folders-{language}", (int)window.Width, 560);

            var expander = FindByName<Expander>(root, "HistoryFoldersExpander");
            Assert.NotNull(expander);
            header = expander!.Header as string;
            expander.IsExpanded = true;
            root.UpdateLayout();
            WpfHarness.DrainViewModelDispatcher();
            root.UpdateLayout();

            var lines = FindAllDescendants<TextBlock>(expander)
                .Where(t => t.Text.Contains("AppData", StringComparison.Ordinal))
                .ToList();
            paths = lines.Select(t => t.Text).ToList();

            var sizes = FindAllDescendants<TextBlock>(expander)
                .Where(t => t.DataContext is CleanupHistoryFolderViewModel folder && t.Text == folder.SizeText)
                .ToList();
            rightEdges = sizes.Select(t => Math.Round(t.TranslatePoint(new Point(t.ActualWidth, 0), expander).X, 1)).ToList();
        });

        Assert.Equal(language == "de" ? "Größte entfernte Ordner" : "Largest removed folders", header);
        Assert.Equal(3, paths.Count);
        Assert.Equal(3, rightEdges.Count);
        Assert.Single(rightEdges.Distinct());
    }
}
