using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Interop;
using WpfContextMenu = System.Windows.Controls.ContextMenu;
using WpfMenuItem = System.Windows.Controls.MenuItem;
using WpfSeparator = System.Windows.Controls.Separator;

namespace UltimateUpdater.Services.App;

/// <summary>
/// Tray presence: the count line, open / scan now, the windows (clean up, uninstall, history, settings, help) and exit, plus the balloon used for interval-scan
/// results. Uses the icon embedded in the executable, so it follows whatever icon the build ships.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly LoggingService _logging;

    /// <summary>Only set when <see cref="LoadApplicationIcon"/> actually extracted one, never the
    /// shared, framework-owned <see cref="SystemIcons.Application"/> fallback, which must never be
    /// disposed since other code may still hold the same shared instance.</summary>
    private readonly Icon? _ownIcon;

    private WpfContextMenu? _menu;
    private bool _backgroundRun;

    public event Action? OpenRequested;

    /// <summary>Raised when the user clicks a balloon, just before <see cref="OpenRequested"/>: a balloon that points at certain rows selects them first.</summary>
    public event Action? BalloonClicked;

    public event Action? ScanRequested;

    public event Action? CleanupRequested;

    public event Action? UninstallerRequested;

    public event Action? HistoryRequested;

    public event Action? SettingsRequested;

    public event Action? HelpRequested;

    public event Action? ExitRequested;

    /// <summary>The numbers behind the menu's grey first line; the line itself is built per right-click, so it is always in the current language.</summary>
    private TrayStatus _status = TrayStatus.NotChecked;

    /// <summary>The menu's grey first line (the current <see cref="TrayStatus"/> in the current language).</summary>
    internal string SummaryText => _status.Summary();

    /// <summary>Stores what the menu's first line says about the machine. The menu reads it when it opens.</summary>
    public void SetStatus(TrayStatus status)
    {
        _status = status;
        RefreshLocalization();
    }

    /// <summary>The tooltip as <see cref="RefreshLocalization"/> sets it: the app's name with the count (or the install progress) under it, or the scheduled-run text.</summary>
    internal string TooltipText => _backgroundRun
        ? LocalizationService.Instance["TrayBackgroundRun"]
        : _status.Tooltip(LocalizationService.Instance["AppTitle"]);

    public TrayIconService(LoggingService logging)
    {
        _logging = logging;

        _ownIcon = LoadApplicationIcon();

        _notifyIcon = new NotifyIcon
        {
            Icon = _ownIcon ?? SystemIcons.Application,
            Visible = false,
            Text = LocalizationService.Instance["AppTitle"],
        };

        // A single left click opens the window (see HandleMouseUp), so there is no double-click handler.
        _notifyIcon.BalloonTipClicked += (_, _) =>
        {
            BalloonClicked?.Invoke();
            OpenRequested?.Invoke();
        };
        _notifyIcon.MouseUp += OnNotifyIconMouseUp;
    }

    public void Show() => _notifyIcon.Visible = true;

    /// <summary>Takes the icon off the tray without disposing it; <see cref="Show"/> or a balloon brings it back.</summary>
    public void Hide() => _notifyIcon.Visible = false;

    /// <summary>A hidden scheduled run (<c>--background</c>): the tooltip says so instead of naming the app.</summary>
    public void UseBackgroundRunTooltip()
    {
        _backgroundRun = true;
        RefreshLocalization();
    }

    /// <summary>The window was opened by the user: the tooltip is the app's name again.</summary>
    public void UseNormalTooltip()
    {
        _backgroundRun = false;
        RefreshLocalization();
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _notifyIcon.Visible = true;
            _notifyIcon.ShowBalloonTip(10_000, title, message, ToolTipIcon.Info);
            _logging.Info("Tray balloon handed to the shell.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logging.Warn($"Could not show notification: {ex.Message}");
        }
    }

    /// <summary>
    /// Only the tooltip is kept here: the menu is built fresh on every right-click, so it is always in
    /// the current language, and its WPF surfaces follow the theme through the app's dynamic brushes.
    /// </summary>
    public void RefreshLocalization()
    {
        _notifyIcon.Text = TooltipText;
    }

    /// <summary>
    /// The menu is a WPF context menu, not a WinForms strip, so it takes the app's own menu style
    /// (rounded card, soft shadow, hover and press surfaces) and looks like the row menu in both
    /// themes. A WinForms strip could only be rounded with a hard-edged window region laid over its own
    /// square border and the system's corner rounding, which showed as ragged double corners.
    /// </summary>
    private void OnNotifyIconMouseUp(object? sender, MouseEventArgs e) => HandleMouseUp(e.Button);

    /// <summary>A left click opens the window, a right click the menu; any other button does nothing. Internal so a test can drive the click without a real tray icon.</summary>
    internal void HandleMouseUp(MouseButtons button)
    {
        if (button == MouseButtons.Left)
        {
            OpenRequested?.Invoke();
            return;
        }

        if (button != MouseButtons.Right)
            return;

        // A second right-click while the menu is still up replaces it instead of stacking a second one.
        if (_menu is { IsOpen: true })
            _menu.IsOpen = false;

        var menu = BuildMenu();

        // A popup only closes on a click elsewhere while its window is the foreground one, and the tray
        // icon's owner is not, so the menu is brought to the front once it is on screen.
        menu.Opened += (_, _) =>
        {
            if (System.Windows.PresentationSource.FromVisual(menu) is HwndSource source)
                SetForegroundWindow(source.Handle);
        };

        _menu = menu;
        menu.IsOpen = true;
    }

    /// <summary>The menu as it opens on a right-click; public to the tests so a render can check its look.</summary>
    internal WpfContextMenu BuildMenu()
    {
        var menu = new WpfContextMenu
        {
            Placement = PlacementMode.MousePoint,
            StaysOpen = false,
        };

        var strings = LocalizationService.Instance;

        // The grey first line: a label, not an action.
        var summary = new WpfMenuItem { Header = SummaryText, IsEnabled = false, IsHitTestVisible = false, Opacity = 1 };
        summary.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextFillColorSecondaryBrush");
        menu.Items.Add(summary);
        menu.Items.Add(new WpfSeparator());

        menu.Items.Add(CreateItem(strings["TrayOpen"], () => OpenRequested?.Invoke()));
        menu.Items.Add(CreateItem(strings["TrayScan"], () => ScanRequested?.Invoke()));

        // No "install" or "update all" entry on purpose (decision of the owner): a tray click never installs anything.
        menu.Items.Add(new WpfSeparator());
        menu.Items.Add(CreateItem(strings["ToolbarCleanupLabel"], () => CleanupRequested?.Invoke()));
        menu.Items.Add(CreateItem(strings["ToolbarUninstallerLabel"], () => UninstallerRequested?.Invoke()));
        menu.Items.Add(CreateItem(strings["HistoryButton"], () => HistoryRequested?.Invoke()));
        menu.Items.Add(CreateItem(strings["SettingsButton"], () => SettingsRequested?.Invoke()));
        menu.Items.Add(CreateItem(strings["HelpTitle"], () => HelpRequested?.Invoke()));
        menu.Items.Add(new WpfSeparator());
        menu.Items.Add(CreateItem(strings["TrayExit"], () => ExitRequested?.Invoke()));
        return menu;
    }

    private static WpfMenuItem CreateItem(string text, Action onClick)
    {
        var item = new WpfMenuItem { Header = text };
        item.Click += (_, _) => onClick();
        return item;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Null means "use the shared <see cref="SystemIcons.Application"/> fallback": the
    /// caller must not dispose that shared instance, only whatever this method itself extracted.</summary>
    private static Icon? LoadApplicationIcon()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (exePath is not null && File.Exists(exePath))
                return Icon.ExtractAssociatedIcon(exePath);
        }
        catch (Exception)
        {
            // Intentionally broad: whatever goes wrong extracting the exe's own icon, the tray icon
            // must never end up blank: the SystemIcons.Application fallback always renders something.
        }

        return null;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        if (_menu is { IsOpen: true })
            _menu.IsOpen = false;
        _notifyIcon.Dispose();
        _ownIcon?.Dispose();
    }
}
