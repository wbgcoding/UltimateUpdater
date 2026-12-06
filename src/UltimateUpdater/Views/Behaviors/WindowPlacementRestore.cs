using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Views.Main;
using Size = System.Windows.Size;

namespace UltimateUpdater.Views.Behaviors;

/// <summary>
/// Where a secondary window opens: a saved place when it still lies on a current monitor, otherwise its default size
/// shrunk to a share of the work area of the screen under the main window and centred there. The geometry is pure
/// (<see cref="Resolve"/>); <see cref="Apply"/> and <see cref="Capture"/> bridge it to a real window. The main window
/// keeps its own sequence (primary-monitor fallback, maximised handling) on the same
/// <see cref="MainWindow.ResolveRestoreBounds"/> / <see cref="MainWindow.ClampToVisible"/> core.
/// </summary>
internal static class WindowPlacementRestore
{
    /// <summary>How much of the work area a freshly opened default-sized window may take.</summary>
    internal const double DefaultWorkAreaShare = 0.92;

    /// <summary>A saved place is usable when it has a real size and finite numbers (hand-edited JSON, a never-shown window).</summary>
    internal static bool IsUsable(WindowPlacement? placement) =>
        placement is { Width: > 0, Height: > 0 }
        && double.IsFinite(placement.Left) && double.IsFinite(placement.Top)
        && double.IsFinite(placement.Width) && double.IsFinite(placement.Height);

    /// <summary>
    /// The bounds to open with, and whether they came from the saved place. A saved rect that overlaps a monitor
    /// (<paramref name="monitorForSaved"/>) is pulled fully onto that monitor's work area; anything else gets
    /// <paramref name="defaultSize"/> reduced to <see cref="DefaultWorkAreaShare"/> of <paramref name="anchor"/>'s work
    /// area and centred on it.
    /// </summary>
    internal static (Rect Bounds, bool Restored) Resolve(
        WindowPlacement? saved, MainWindow.MonitorArea? monitorForSaved, MainWindow.MonitorArea anchor, Size defaultSize)
    {
        if (IsUsable(saved) && monitorForSaved is { } monitor)
        {
            var rect = new Rect(saved!.Left, saved.Top, saved.Width, saved.Height);
            if (rect.IntersectsWith(monitor.Bounds))
                return (MainWindow.ClampToVisible(rect, monitor.WorkArea), true);
        }

        var work = anchor.WorkArea;
        var width = Math.Min(defaultSize.Width, work.Width * DefaultWorkAreaShare);
        var height = Math.Min(defaultSize.Height, work.Height * DefaultWorkAreaShare);
        var centred = new Rect(work.Left + (work.Width - width) / 2, work.Top + (work.Height - height) / 2, width, height);
        return (MainWindow.ClampToVisible(centred, work), false);
    }

    /// <summary>The monitor under the main window (or the primary one when it is hidden or gone), in DIPs.</summary>
    private static MainWindow.MonitorArea AnchorMonitor(Window window)
    {
        var main = Application.Current?.MainWindow;
        var handle = main is { IsVisible: true } && main != window
            ? new WindowInteropHelper(main).Handle
            : IntPtr.Zero;

        if (handle == IntPtr.Zero)
            return MainWindow.PrimaryMonitorArea();

        var dpi = VisualTreeHelper.GetDpi(main!);
        var screen = System.Windows.Forms.Screen.FromHandle(handle);
        return new MainWindow.MonitorArea(ToDips(screen.Bounds, dpi), ToDips(screen.WorkingArea, dpi));
    }

    private static Rect ToDips(System.Drawing.Rectangle pixels, DpiScale dpi) =>
        new(pixels.Left / dpi.DpiScaleX, pixels.Top / dpi.DpiScaleY, pixels.Width / dpi.DpiScaleX, pixels.Height / dpi.DpiScaleY);

    /// <summary>
    /// Sizes and places <paramref name="window"/> before it is first shown (call from <c>SourceInitialized</c>).
    /// <paramref name="defaultSize"/> is the size the XAML declares, read before any other fitting shrank it.
    /// </summary>
    internal static void Apply(Window window, WindowPlacement? saved, Size defaultSize)
    {
        var anchor = AnchorMonitor(window);
        var monitorForSaved = IsUsable(saved)
            ? MainWindow.MonitorFor(new Rect(saved!.Left, saved.Top, saved.Width, saved.Height))
            : (MainWindow.MonitorArea?)null;

        var (bounds, restored) = Resolve(saved, monitorForSaved, anchor, defaultSize);

        // Any other startup location re-centres the window and discards these bounds; a minimum larger than the work area makes WPF grow the window past the clamp.
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.MinWidth = Math.Min(window.MinWidth, bounds.Width);
        window.MinHeight = Math.Min(window.MinHeight, bounds.Height);
        window.Left = bounds.Left;
        window.Top = bounds.Top;
        window.Width = bounds.Width;
        window.Height = bounds.Height;

        if (restored && saved is { Maximized: true })
            window.WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// The place to remember for <paramref name="window"/>, or null when it has none worth keeping (never shown: NaN
    /// cannot be written as JSON). A maximised or minimised window reports its restore bounds, never the frame it is
    /// currently stretched to; <paramref name="maximized"/> says whether it should come back maximised.
    /// </summary>
    internal static WindowPlacement? Capture(Window window, bool maximized)
    {
        var bounds = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;

        if (bounds.IsEmpty || !double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top)
            || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height)
            || bounds.Width <= 0 || bounds.Height <= 0)
            return null;

        return new WindowPlacement
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            Maximized = maximized,
        };
    }
}
