using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The task editor in its fullest state (a blocked folder, a move into one zip archive, admin rights ticked, a test result): every part is on screen, inside the window's width, and the reasons show in their own lines.</summary>
    [Theory]
    [InlineData("en", "light")]
    [InlineData("en", "dark")]
    [InlineData("de", "light")]
    [InlineData("de", "dark")]
    public void Custom_task_window_renders(string language, string themeName)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(themeName);

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var store = new CustomCleanupTaskStore(settings, logging, new AnyFolderPathProbe());
            var editor = new CustomCleanupTaskEditorViewModel(
                null, store, new AnyFolderPathProbe(), (_, _) => Task.FromResult(new CustomTaskRunResult(12, 48L * 1024 * 1024, 0, 0, null)), TimeSpan.Zero)
            {
                Name = "Scans archivieren",
                Folder = @"C:\Windows\System32",
                IsFilterPattern = true,
                NamePatterns = "*.pdf;*.tmp",
                IsActionMove = true,
                Destination = @"D:\Archiv",
                Zip = CustomTaskZipMode.OneArchive,
                RunElevated = true,
            };
            Task.Run(() => editor.ValidateAsync()).GetAwaiter().GetResult();
            Task.Run(() => editor.TestCommand.ExecuteAsync(null)).GetAwaiter().GetResult();
            editor.IsActionDelete = true;
            editor.IsActionMove = true;
            Task.Run(() => editor.ValidateAsync()).GetAwaiter().GetResult();

            var window = new CustomCleanupTaskWindow(editor);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"custom-task-window-{language}-{themeName}", (int)window.Width, 900);

            // The window is a fixed width: nothing may reach past its content, and the scrolled body leaves no sideways overflow.
            var width = content.ActualWidth;
            foreach (var name in new[]
            {
                "NameBox", "FolderBox", "BrowseFolderButton", "FolderReasonText", "SubfoldersBox", "FilterAllRadio", "FilterOlderRadio",
                "AgeBox", "AgeUnitBox", "FilterPatternRadio", "PatternsBox", "FilterLargerRadio", "SizeBox", "SizeUnitBox", "FilterSmallerRadio",
                "ActionDeleteRadio", "ActionRecycleRadio", "ActionMoveRadio", "DestinationBox", "BrowseDestinationButton", "ZipBox", "LevelBox",
                "PatternBox", "PatternPreviewText", "PatternTokensText", "RemoveEmptyBox", "RunElevatedBox", "RunElevatedWarningText",
                "TestButton", "TestResultText", "CancelButton", "SaveButton",
            })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.Visibility == Visibility.Visible && element.ActualWidth > 0 && element.ActualHeight > 0, $"{name} must be on screen");
                var box = BoundsIn(content, element);
                Assert.True(box.Left >= -0.5 && box.Right <= width + 0.5, $"{name} {box} leaves the window ({width})");
            }

            // Every text that wraps shows all its lines: its height reaches what its width asks for.
            foreach (var name in new[] { "FolderReasonText", "RunElevatedWarningText", "PatternTokensText", "TestResultText" })
            {
                var block = FindByName<TextBlock>(content, name)!;
                block.Measure(new Size(block.ActualWidth + block.Margin.Left + block.Margin.Right, double.PositiveInfinity));
                Assert.True(block.ActualHeight + block.Margin.Top + block.Margin.Bottom >= block.DesiredSize.Height - 0.5, $"{name} is clipped");
            }

            Assert.False(FindByName<RadioButton>(content, "ActionRecycleRadio")!.IsEnabled, "recycle is off with admin rights");
            Assert.False(FindByName<Button>(content, "SaveButton")!.IsEnabled, "Save waits for a valid folder");
            Assert.True(FindByName<Button>(content, "SaveButton")!.IsDefault, "Enter saves");
            Assert.False(string.IsNullOrEmpty(FindByName<TextBlock>(content, "FolderReasonText")!.Text));

            var bottom = BoundsIn(content, FindByName<FrameworkElement>(content, "SaveButton")!).Bottom;
            Assert.True(bottom <= content.ActualHeight + 0.5, "the buttons stay inside the window");
        });

        AssertRendered(result);
    }
}
