using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Views.Main;

namespace UltimateUpdater.Views.Uninstall;

public partial class UninstallerWindow
{
    private void RestoreWindowSize()
    {
        if (_viewModel.Settings?.Current.Ui.UninstallerWindowPlacement is not { Width: > 0, Height: > 0 } saved
            || !double.IsFinite(saved.Width) || !double.IsFinite(saved.Height))
            return;

        var monitor = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
        var dpi = VisualTreeHelper.GetDpi(this);
        var area = monitor.WorkingArea;
        var workArea = new Rect(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY,
            area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
        var monitorArea = new MainWindow.MonitorArea(workArea, workArea);
        var size = new System.Windows.Size(Math.Max(saved.Width, MinWidth), Math.Max(saved.Height, MinHeight));

        // Keep the centre chosen for this opening when the main window has placed the dialog.
        Rect? centred = WindowStartupLocation == WindowStartupLocation.Manual && double.IsFinite(Left) && double.IsFinite(Top)
            ? new Rect(Left + (Width - size.Width) / 2, Top + (Height - size.Height) / 2, size.Width, size.Height)
            : null;
        var (bounds, _) = MainWindow.ResolveRestoreBounds(centred, monitorArea, monitorArea, size);

        WindowStartupLocation = WindowStartupLocation.Manual;
        MinWidth = Math.Min(MinWidth, bounds.Width);
        MinHeight = Math.Min(MinHeight, bounds.Height);
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
    }

    private void SaveWindowSize()
    {
        if (!IsLoaded || _viewModel.Settings is not { } settings)
            return;

        var bounds = RestoreBounds;
        if (bounds.IsEmpty || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height)
            || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        settings.Current.Ui.UninstallerWindowPlacement = new WindowPlacement { Width = bounds.Width, Height = bounds.Height };
        settings.SaveDeferred();
    }
}
