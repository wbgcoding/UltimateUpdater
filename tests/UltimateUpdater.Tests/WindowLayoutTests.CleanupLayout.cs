using System.Windows;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Views.Behaviors;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>A real cleanup window, so the sizes below are the ones the XAML declares and not a copy of them.</summary>
    private static T WithCleanupWindow<T>(Func<CleanupWindow, T> read)
    {
        T? value = default;

        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(
                new UltimateUpdater.Services.Cleanup.CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            value = read(new CleanupWindow(viewModel));
        });

        return value!;
    }

    [Fact]
    public void Cleanup_window_default_size_is_clamped_to_a_small_work_area()
    {
        var declared = WithCleanupWindow(window => new Size(window.Width, window.Height));
        Assert.Equal(new Size(1180, 960), declared);

        var small = new MainWindow.MonitorArea(new Rect(0, 0, 1366, 768), new Rect(0, 0, 1366, 728));
        var (bounds, restored) = WindowPlacementRestore.Resolve(null, null, small, declared);

        Assert.False(restored);
        Assert.True(small.WorkArea.Contains(bounds), $"{bounds} must lie inside {small.WorkArea}");
        Assert.True(bounds.Height <= small.WorkArea.Height * WindowPlacementRestore.DefaultWorkAreaShare + 0.001);
    }

    [Fact]
    public void Cleanup_window_restores_a_saved_placement_on_a_visible_screen()
    {
        var declared = WithCleanupWindow(window => new Size(window.Width, window.Height));
        var screen = new MainWindow.MonitorArea(new Rect(0, 0, 2560, 1440), new Rect(0, 0, 2560, 1400));
        var saved = new WindowPlacement { Left = 300, Top = 120, Width = 1000, Height = 800, Maximized = false };

        var (bounds, restored) = WindowPlacementRestore.Resolve(saved, screen, screen, declared);

        Assert.True(restored);
        Assert.Equal(new Rect(300, 120, 1000, 800), bounds);
    }

    [Fact]
    public void Cleanup_window_ignores_a_placement_on_a_missing_screen()
    {
        var declared = WithCleanupWindow(window => new Size(window.Width, window.Height));
        var screen = new MainWindow.MonitorArea(new Rect(0, 0, 1920, 1200), new Rect(0, 0, 1920, 1160));
        var saved = new WindowPlacement { Left = 4200, Top = 100, Width = 1000, Height = 800 };

        var (bounds, restored) = WindowPlacementRestore.Resolve(saved, null, screen, declared);

        Assert.False(restored);
        Assert.Equal(declared, bounds.Size);
        Assert.True(screen.WorkArea.Contains(bounds));
    }
}
