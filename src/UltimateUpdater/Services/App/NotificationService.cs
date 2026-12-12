using System.Runtime.Versioning;
using System.Windows;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Formatting;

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
    private readonly AutomationStateStore _state;
    private readonly object _heldLock = new();
    private readonly List<(DateTimeOffset At, string Title, string Message)> _held = [];

    /// <summary>Messages kept while the user is busy; the newest ones win.</summary>
    internal const int MaxHeld = 5;

    /// <summary>A held message older than this is stale news and dropped instead of shown.</summary>
    internal static readonly TimeSpan MaxHeldAge = TimeSpan.FromHours(6);

    /// <summary>Test seam: raise the event on the calling thread, since a Logic test has no WPF application.</summary>
    internal bool RaiseWithoutApplicationForTest { get; set; }

    public NotificationService(SettingsService settings, LoggingService logging, AutomationStateStore? state = null)
    {
        _settings = settings;
        _logging = logging;
        _state = state ?? new AutomationStateStore(logging);
    }

    /// <summary>Raised with (title, message) when something should be shown; the tray icon renders it.</summary>
    public event Action<string, string>? NotificationRequested;

    /// <summary>
    /// Tells about the installable updates the user has not been told about yet, naming the first one ("Firefox 134
    /// and 2 more"). Every current row counts as told afterwards, so the next scan stays quiet about it.
    /// </summary>
    public void NotifyUpdatesFound(IReadOnlyList<(string Key, string Name, string? Version, bool Critical)> rows)
    {
        var notify = _settings.Current.Notify;
        if (!notify.OnFound || rows.Count == 0)
            return;

        var known = _state.LoadNotifiedKeys();
        var fresh = rows.Where(row => !known.Contains(row.Key) && (!notify.CriticalOnly || row.Critical)).ToList();
        if (fresh.Count == 0)
        {
            _logging.Info("Not notifying: nothing new since the last message.");
            return;
        }

        var ordered = fresh
            .OrderByDescending(row => row.Critical)
            .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var critical = ordered.Count(row => row.Critical);
        var first = ordered[0];
        var strings = LocalizationService.Instance;

        var message = ordered.Count == 1
            ? string.Format(strings[first.Critical ? "NotifyNewOneCritical" : "NotifyNewOne"], first.Name, first.Version)
            : string.Format(
                strings[critical > 0 ? "NotifyNewManyWithCritical" : "NotifyNewMany"],
                first.Name, first.Version, ordered.Count - 1, critical);

        // An empty version leaves a double space behind.
        while (message.Contains("  ", StringComparison.Ordinal))
            message = message.Replace("  ", " ", StringComparison.Ordinal);

        _logging.Info($"Notifying about {ordered.Count} new update(s), {critical} critical.");

        Raise(strings["AppTitle"], message.Trim());
        _state.AddNotifiedKeys(rows.Select(row => row.Key));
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
    /// Tells a tray user that a new app version is ready, once per version and only while the main window is hidden
    /// (a visible window shows the banner anyway). The balloon only opens the window, where the banner offers the
    /// update; nothing installs from here. Follows the same "notify when updates are found" switch as the update scan.
    /// </summary>
    public void NotifySelfUpdateAvailable(string version, bool mainWindowVisible)
    {
        var selfUpdate = _settings.Current.SelfUpdate;
        if (mainWindowVisible
            || !_settings.Current.Notify.OnFound
            || string.Equals(selfUpdate.LastNotifiedVersion, version, StringComparison.OrdinalIgnoreCase))
            return;

        var strings = LocalizationService.Instance;
        Raise(strings["NotifySelfUpdateTitle"], string.Format(strings["NotifySelfUpdateBody"], version));

        selfUpdate.LastNotifiedVersion = version;
        _settings.SaveDeferred();
    }

    /// <summary>
    /// "7 updated, 1 failed": the one balloon at the end of a run the user started and cannot see. No visibility
    /// check in here, the caller decides whether anybody is watching; a click on the balloon opens the window.
    /// Without failures the body is just the count.
    /// </summary>
    public void NotifyRunFinished(int updated, int failed)
    {
        var strings = LocalizationService.Instance;
        var body = failed > 0
            ? string.Format(strings["NotifyRunFinishedBody"], updated, failed)
            : string.Format(strings["NotifyRunFinishedBodyOk"], updated);

        Raise(strings["NotifyRunFinishedTitle"], body);
    }

    /// <summary>
    /// The one message an automatic update run ends with: what was updated, what was skipped because it is running and
    /// what failed, one line each, empty parts left out. Returns the text it raised (null when there was nothing to say), so
    /// the caller can tell its balloon from any other one. It is not tied to the "notify when updates are found" switch:
    /// it reports something done on the user's behalf. A busy user gets it later like every other message.
    /// </summary>
    public string? NotifyAutomaticRun(IReadOnlyList<string> updatedNames, int skippedRunning, int failed)
    {
        var strings = LocalizationService.Instance;
        var lines = new List<string>(3);
        if (updatedNames.Count == 1)
            lines.Add(string.Format(strings["AutoUpdateDoneOne"], updatedNames[0]));
        else if (updatedNames.Count > 1)
            lines.Add(string.Format(strings["AutoUpdateDoneMany"], updatedNames.Count));

        if (skippedRunning > 0)
            lines.Add(string.Format(strings["AutoUpdateSkipped"], skippedRunning));

        if (failed > 0)
            lines.Add(string.Format(strings["AutoUpdateFailed"], failed));

        if (lines.Count == 0)
            return null;

        var message = string.Join('\n', lines);
        _logging.Info($"Automatic update run: {updatedNames.Count} updated, {skippedRunning} skipped because running, {failed} failed.");
        Raise(strings["AppTitle"], message);
        return message;
    }

    /// <summary>
    /// A balloon for a scheduled job that did something on the user's behalf (a cleanup plan freed space, a task ran). Not
    /// tied to the "notify when updates are found" switch, and held back like every other message while the user is busy.
    /// </summary>
    public void NotifyMessage(string title, string message) => Raise(title, message);

    /// <summary>
    /// "Clean up finished: 3.4 GB freed": the one balloon at the end of a cleanup the user started and then minimised
    /// the window of. No visibility check in here, the caller decides whether anybody is watching. A scheduled plan
    /// tells the same fact through its own balloon (it names the plan), so it does not call this.
    /// </summary>
    public void NotifyCleanupFinished(long freedBytes)
    {
        var strings = LocalizationService.Instance;
        Raise(strings["AppTitle"], string.Format(strings["NotifyCleanupFinished"], ByteSize.Format(freedBytes)));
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
