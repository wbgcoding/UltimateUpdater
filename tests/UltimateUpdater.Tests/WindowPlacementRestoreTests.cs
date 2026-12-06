using System.Windows;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Views.Behaviors;

namespace UltimateUpdater.Tests;

/// <summary>
/// The geometry behind where a secondary window opens: the remembered place when it is still on a monitor, else the
/// default size shrunk to the screen and centred. Pure rectangles, no window.
/// </summary>
public class WindowPlacementRestoreTests
{
    private static readonly MainWindow.MonitorArea Primary =
        new(new Rect(0, 0, 1920, 1200), new Rect(0, 0, 1920, 1160));

    private static readonly MainWindow.MonitorArea Small =
        new(new Rect(0, 0, 1366, 768), new Rect(0, 0, 1366, 728));

    private static readonly Size Default = new(1180, 960);

    [Fact]
    public void The_default_size_fits_a_roomy_work_area_and_is_centred()
    {
        var (bounds, restored) = WindowPlacementRestore.Resolve(null, null, Primary, Default);

        Assert.False(restored);
        Assert.Equal(Default, bounds.Size);
        Assert.Equal((1920 - 1180) / 2.0, bounds.Left, 3);
        Assert.Equal((1160 - 960) / 2.0, bounds.Top, 3);
    }

    [Fact]
    public void The_default_size_is_clamped_to_a_share_of_a_small_work_area()
    {
        var (bounds, restored) = WindowPlacementRestore.Resolve(null, null, Small, Default);

        Assert.False(restored);
        Assert.True(Small.WorkArea.Contains(bounds), $"{bounds} must lie inside {Small.WorkArea}");
        Assert.Equal(728 * WindowPlacementRestore.DefaultWorkAreaShare, bounds.Height, 3);
        Assert.Equal(1180, bounds.Width, 3);
        Assert.Equal(Small.WorkArea.Left + (Small.WorkArea.Width - bounds.Width) / 2, bounds.Left, 3);
    }

    [Fact]
    public void A_saved_place_on_a_visible_screen_is_restored_as_it_was()
    {
        var saved = new WindowPlacement { Left = 200, Top = 100, Width = 1000, Height = 700 };

        var (bounds, restored) = WindowPlacementRestore.Resolve(saved, Primary, Primary, Default);

        Assert.True(restored);
        Assert.Equal(new Rect(200, 100, 1000, 700), bounds);
    }

    [Fact]
    public void A_saved_place_that_hangs_off_the_screen_is_pulled_back_onto_it()
    {
        var saved = new WindowPlacement { Left = 1500, Top = 600, Width = 1000, Height = 700 };

        var (bounds, restored) = WindowPlacementRestore.Resolve(saved, Primary, Primary, Default);

        Assert.True(restored);
        Assert.True(Primary.WorkArea.Contains(bounds), $"{bounds} must lie inside {Primary.WorkArea}");
    }

    [Fact]
    public void A_saved_place_on_a_missing_screen_falls_back_to_the_centred_default()
    {
        // Saved on a second monitor that is gone: the OS finds no monitor under it, so none is passed in.
        var saved = new WindowPlacement { Left = 3000, Top = 200, Width = 1000, Height = 700 };

        var (bounds, restored) = WindowPlacementRestore.Resolve(saved, null, Primary, Default);

        Assert.False(restored);
        Assert.Equal(Default, bounds.Size);
        Assert.True(Primary.WorkArea.Contains(bounds));
    }

    [Fact]
    public void A_saved_place_that_misses_the_monitor_it_was_matched_to_is_ignored()
    {
        var saved = new WindowPlacement { Left = 5000, Top = 5000, Width = 800, Height = 600 };

        var (_, restored) = WindowPlacementRestore.Resolve(saved, Primary, Primary, Default);

        Assert.False(restored);
    }

    [Theory]
    [InlineData(0, 700)]
    [InlineData(1000, -5)]
    [InlineData(double.NaN, 700)]
    [InlineData(1000, double.PositiveInfinity)]
    public void A_place_without_a_real_size_is_not_usable(double width, double height)
    {
        Assert.False(WindowPlacementRestore.IsUsable(new WindowPlacement { Left = 0, Top = 0, Width = width, Height = height }));
    }

    [Fact]
    public void A_missing_place_is_not_usable_and_a_real_one_is()
    {
        Assert.False(WindowPlacementRestore.IsUsable(null));
        Assert.True(WindowPlacementRestore.IsUsable(new WindowPlacement { Left = -20, Top = 10, Width = 900, Height = 600 }));
    }
}
