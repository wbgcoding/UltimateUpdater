using System.Runtime.Versioning;
using System.Windows;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Services.App;

/// <summary>
/// Scheduled scan results only notify; automatic installs are a separate opt-in job (AutoUpdateRunner).
/// While the user is busy (full-screen game, presentation, do not disturb) messages wait and come out later.
/// Uses the tray icon's balloon tip, which needs no packaged identity and no external dependency;
/// a toast is never the only channel, the window always shows the same result.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class NotificationService
{
    private readonly SettingsService _settings;
    private readonly LoggingService _logging;
    private readonly object _heldLock = new();
    private readonly List<(DateTimeOffset At, string Title, string Message)> _held = [];

    /// <summary>Messages kept while the user is busy; the newest ones win.</summary>
    internal const int MaxHeld = 5;

    /// <summary>A held message older than this is stale news and dropped instead of shown.</summary>
    internal static readonly TimeSpan MaxHeldAge = TimeSpan.FromHours(6);

    /// <summary>Test seam: raise the event on the calling thread, since a Logic test has no WPF application.</summary>
    internal bool RaiseWithoutApplicationForTest { get; set; }

    public NotificationService(SettingsService settings, LoggingService logging)
    {
        _settings = settings;
        _logging = logging;
    }

    /// <summary>Raised with (title, message) when something should be shown; the tray icon renders it.</summary>
    public event Action<string, string>? NotificationRequested;

    public void NotifyUpdatesFound(int total, int critical)
    {
        var notify = _settings.Current.Notify;
        if (!notify.OnFound || total == 0)
            return;

        if (notify.CriticalOnly && critical == 0)
            return;

        var title = LocalizationService.Instance["AppTitle"];
        var key = (critical > 0, total == 1) switch
        {
            (true, true) => "NotifyFoundOneWithCritical",
            (true, false) => "NotifyFoundWithCritical",
            (false, true) => "NotifyFoundOne",
            (false, false) => "NotifyFound",
        };

        var message = string.Format(LocalizationService.Instance[key], total, critical);

        _logging.Info($"Notifying about {total} update(s), {critical} critical.");

        Raise(title, message);
    }

    /// <summary>
    /// Shows what was held back while the user was busy, unless they still are. Messages older than six hours
    /// are dropped: they describe a state that has long moved on.
    /// </summary>
    public void FlushHeld() => FlushHeld(DateTimeOffset.Now);

    internal int HeldCount
    {
        get
        {
            lock (_heldLock)
                return _held.Count;
        }
    }

    internal void FlushHeld(DateTimeOffset now)
    {
        if (IsHoldingBack())
            return;

        List<(DateTimeOffset At, string Title, string Message)> due;
        lock (_heldLock)
        {
            due = _held.Where(item => now - item.At <= MaxHeldAge).ToList();
            _held.Clear();
        }

        foreach (var item in due)
            Dispatch(item.Title, item.Message);
    }

    private bool IsHoldingBack() =>
        _settings.Current.Automation.Conditions.QuietWhileBusy && QuietMode.IsUserBusy();

    private void Raise(string title, string message)
    {
        if (!IsHoldingBack())
        {
            Dispatch(title, message);
            return;
        }

        lock (_heldLock)
        {
            _held.Add((DateTimeOffset.Now, title, message));
            while (_held.Count > MaxHeld)
                _held.RemoveAt(0);
        }

        _logging.Info("Holding a notification back while the user is busy.");
    }

    private void Dispatch(string title, string message)
    {
        if (RaiseWithoutApplicationForTest)
        {
            NotificationRequested?.Invoke(title, message);
            return;
        }

        // Null-conditional like every other Application.Current use in this app: an interval scan finishing
        // during shutdown has no Application left, and this runs from an async-void timer tick where the
        // resulting NullReferenceException has nowhere to go but the process.
        Application.Current?.Dispatcher.Invoke(() => NotificationRequested?.Invoke(title, message));
    }

    /// <summary>
    /// A batch that finished while the window was hidden to tray never opens the restart dialog
    /// (nobody is watching for it); the banner still shows once the window is reopened, and this balloon
    /// is the one thing that reaches the user right away. Reuses the same sentence the banner itself
    /// shows, no separate copy for the same fact told twice.
    /// </summary>
    public void NotifyRebootNeeded(int count)
    {
        var title = LocalizationService.Instance["AppTitle"];
        var message = string.Format(
            LocalizationService.Instance[count == 1 ? "RebootRequiredInfoOne" : "RebootRequiredInfo"], count);

        Raise(title, message);
    }
}
