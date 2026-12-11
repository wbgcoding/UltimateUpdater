using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>Two extra drives reached by the ticked rows: the header lists them under the system line, in German, inside the window.</summary>
    [Fact]
    public void Cleanup_window_lists_every_affected_drive_in_german()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            CleanupTarget Defrag(string drive) =>
                new("defrag-" + drive, "x", "y", CleanupKind.Defragmentation, DefaultEnabled: false, CleanupRiskLevel.Safe, "x")
                {
                    DriveLetter = drive + ":",
                };

            var viewModel = new CleanupViewModel(
                new CleanupService(logging), logging, settings, history: null,
                catalogBuilder: _ => [Defrag("D"), Defrag("E")]);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            foreach (var item in viewModel.Items)
                item.IsScanning = false;

            viewModel.IsLocalFixedReader = _ => true;
            viewModel.FreeBytesReader = root => root.StartsWith('D') ? 120_000_000_000L : 64_000_000_000L;
            foreach (var item in viewModel.Items)
                item.IsSelected = true;

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, "cleanup-drives-de", (int)window.Width, (int)window.Height);

            var list = FindByName<ItemsControl>(content, "OtherDrivesList");
            Assert.NotNull(list);
            Assert.Equal(Visibility.Visible, list!.Visibility);
            Assert.Equal(2, list.Items.Count);
            Assert.EndsWith("frei", (string)list.Items[0]!);
            Assert.True(list.ActualHeight > 0 && list.ActualWidth > 0, "the drive list is not laid out");

            var left = list.TransformToAncestor(content).Transform(new Point(0, 0)).X;
            Assert.True(left >= 0 && left + list.ActualWidth <= content.ActualWidth,
                $"drive list x {left:0.0} width {list.ActualWidth:0.0} leaves the window");
        });

        AssertRendered(result);
    }
}
