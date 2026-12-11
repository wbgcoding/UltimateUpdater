using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The custom tasks section with two tasks at the window's smallest width: header with the add button, one card per task with its title and summary, nothing clipped past the card's right edge.</summary>
    [Theory]
    [InlineData("de", "light")]
    [InlineData("de", "dark")]
    [InlineData("en", "light")]
    public void Cleanup_custom_tasks_section_renders_two_tasks(string language, string themeName)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(themeName);

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var store = new CustomCleanupTaskStore(settings, logging, new AnyFolderPathProbe());
            Assert.Null(store.Save(new CustomCleanupTask
            {
                Name = "Alte Downloads",
                SourceFolder = @"D:\Downloads",
                Filter = CustomTaskFilterKind.OlderThan,
                AgeValue = 30,
                AgeUnit = CustomTaskAgeUnit.Days,
                Action = CustomTaskAction.Delete,
            }));
            Assert.Null(store.Save(new CustomCleanupTask
            {
                Name = "Scans archivieren",
                SourceFolder = @"D:\Scans",
                Filter = CustomTaskFilterKind.NamePattern,
                NamePatterns = "*.pdf;*.tmp",
                Action = CustomTaskAction.Move,
                DestinationFolder = @"D:\Archiv",
                Zip = CustomTaskZipMode.PerFile,
                RunElevated = true,
            }));

            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings, customTasks: store);
            WpfHarness.WaitForCleanupCatalog(viewModel);
            WpfHarness.DrainViewModelDispatcher();
            foreach (var item in viewModel.Items)
                item.IsScanning = false;

            var group = viewModel.Groups.Single(g => g.Key == CleanupGroupKey.CustomTasks);
            Assert.Equal(2, group.Items.Count);
            group.IsExpanded = true;

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"cleanup-custom-tasks-{language}-{themeName}", (int)window.MinWidth, 1400);

            var card = FindByName<Border>(content, "CleanupTargetsCard")!;
            var scroll = FindFirstDescendant<ScrollViewer>(card)!;
            scroll.ScrollToEnd();
            scroll.UpdateLayout();

            // The header template is instantiated once per section; only the last (custom tasks) section shows the actions.
            var add = FindAllByName<FrameworkElement>(content, "AddCustomTaskButton").Last();
            Assert.True(add.ActualWidth > 0 && add.ActualHeight > 0, "the add button must be on screen");
            var addBox = add.TransformToAncestor(card).TransformBounds(new Rect(0, 0, add.ActualWidth, add.ActualHeight));
            Assert.True(addBox.Right <= card.ActualWidth, $"add button {addBox} leaves the card ({card.ActualWidth})");

            foreach (var title in new[] { "Alte Downloads", "Scans archivieren" })
            {
                var block = FindAllDescendants<TextBlock>(card).FirstOrDefault(t => t.Text == title && t.ActualWidth > 0);
                Assert.True(block is not null, $"the row '{title}' must be on screen");
                var box = block!.TransformToAncestor(card).TransformBounds(new Rect(0, 0, block.ActualWidth, block.ActualHeight));
                Assert.True(box.Right <= card.ActualWidth, $"row title {box} leaves the card ({card.ActualWidth})");
            }

            var empty = FindAllByName<FrameworkElement>(content, "CustomTasksEmptyHint").Last();
            Assert.True(empty.Visibility != Visibility.Visible || empty.ActualWidth == 0, "the empty hint belongs to a section without tasks");
        });

        AssertRendered(result);
    }
}
