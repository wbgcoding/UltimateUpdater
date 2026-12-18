using System.Windows.Media;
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
                AgeValue = 30,
                AgeUnit = CustomTaskAgeUnit.Days,
                Action = CustomTaskAction.Delete,
            }));
            Assert.Null(store.Save(new CustomCleanupTask
            {
                Name = "Scans archivieren",
                SourceFolder = @"D:\Scans",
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

    /// <summary>The add-task button must look as clickable as it is: enabled, nothing above it dimming it, and its label readable against its own fill in both themes. A section with no task (or only tasks that free no space) used to sit at 55 % opacity like a scanned category that found nothing, which greyed the button with it.</summary>
    [Theory]
    [InlineData("light", 0)]
    [InlineData("dark", 0)]
    [InlineData("light", 1)]
    [InlineData("dark", 1)]
    public void Cleanup_custom_tasks_add_button_looks_enabled(string themeName, int taskCount)
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            ApplyTheme(themeName);

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var store = new CustomCleanupTaskStore(settings, logging, new AnyFolderPathProbe());
            for (var i = 0; i < taskCount; i++)
            {
                Assert.Null(store.Save(new CustomCleanupTask
                {
                    Name = "Old downloads",
                    SourceFolder = @"D:\Downloads",
                    AgeValue = 30,
                    AgeUnit = CustomTaskAgeUnit.Days,
                    Action = CustomTaskAction.Delete,
                }));
            }

            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings, customTasks: store);
            WpfHarness.WaitForCleanupCatalog(viewModel);
            WpfHarness.DrainViewModelDispatcher();
            foreach (var item in viewModel.Items)
                item.IsScanning = false;

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            AssertRendered(WpfHarness.RenderWindow(window, $"cleanup-custom-add-{themeName}-{taskCount}", (int)window.MinWidth, 1400));

            var add = (System.Windows.Controls.Button)FindAllByName<FrameworkElement>(content, "AddCustomTaskButton").Last();
            Assert.True(add.IsEnabled, "the add button must be enabled");
            Assert.True(add.IsHitTestVisible, "the add button must take clicks");

            // Every ancestor's opacity multiplies into what is drawn; a dimmed section or header greys the button.
            var opacity = 1.0;
            for (DependencyObject? node = add; node is not null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is UIElement element)
                    opacity *= element.Opacity;
            }

            Assert.Equal(1.0, opacity, 3);

            var label = FindAllDescendants<TextBlock>(add).First(t => t.Text == (string)add.Content);
            var foreground = ((SolidColorBrush)label.Foreground).Color;
            var fill = ((SolidColorBrush)add.Background).Color;
            var page = themeName == "dark" ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xFA, 0xFA, 0xFA);
            var drawnFill = Over(fill, page);
            var drawnText = Over(foreground, drawnFill);
            var contrast = AccentPalette.Contrast(drawnText, drawnFill);
            Assert.True(contrast >= 4.5, $"{themeName}: label {drawnText} on fill {drawnFill} is only {contrast:0.0}:1");
        });
    }

    private static Color Over(Color source, Color under)
    {
        var a = source.A / 255.0;
        byte Mix(byte s, byte b) => (byte)((s * a) + (b * (1 - a)));
        return Color.FromRgb(Mix(source.R, under.R), Mix(source.G, under.G), Mix(source.B, under.B));
    }
}
