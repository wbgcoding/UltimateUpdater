using System.Threading;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// Keeps the app's tasks in the Task Scheduler equal to what the settings ask for: exactly one task per enabled
/// job with a schedule, none when background tasks are off or when the service owns the schedules (so no job
/// runs twice). Runs only in the normal, unelevated app: the elevated worker has no settings and an unattended
/// run touches nothing. A task whose fingerprint (<see cref="AutomationTaskXml.Fingerprint"/>) already matches
/// is not rewritten; one whose exe path or trigger changed is. Blocking COM underneath, so everything runs on a
/// pool thread and one sync at a time.
/// </summary>
internal sealed class AutomationTaskSync : IDisposable
{
    internal static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);

    private readonly ITaskSchedulerClient _client;
    private readonly Func<AutomationSettings> _automation;
    private readonly Func<StartupManagerSettings> _startup;
    private readonly Func<bool> _serviceRouteActive;
    private readonly LoggingService? _logging;
    private readonly string _sid;
    private readonly Func<string?> _exePath;
    private readonly Func<DateTime> _now;
    private readonly Func<string, bool>? _customTaskExists;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly System.Threading.Timer _debounce;
    private string? _syncedSignature;
    private string? _lastError;

    /// <param name="serviceRouteActive">True while the background service owns every schedule (route Service).</param>
    /// <param name="exePath">The running exe; default <see cref="Environment.ProcessPath"/>.</param>
    public AutomationTaskSync(
        ITaskSchedulerClient client, Func<AutomationSettings> automation, Func<StartupManagerSettings> startup,
        Func<bool> serviceRouteActive, LoggingService? logging = null, string? sid = null,
        Func<string?>? exePath = null, Func<DateTime>? now = null, Func<string, bool>? customTaskExists = null)
    {
        _customTaskExists = customTaskExists;
        _client = client;
        _automation = automation;
        _startup = startup;
        _serviceRouteActive = serviceRouteActive;
        _logging = logging;
        _sid = sid ?? TaskSchedulerClient.CurrentSid();
        _exePath = exePath ?? (() => Environment.ProcessPath);
        _now = now ?? (() => DateTime.Now);
        _debounce = new System.Threading.Timer(_ => _ = RunDebouncedAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Why the last sync could not place a task (shown by the settings page), or null when it went fine.</summary>
    public string? LastError => Volatile.Read(ref _lastError);

    /// <summary>Raised when <see cref="LastError"/> changed, on a pool thread.</summary>
    public event Action? LastErrorChanged;

    /// <summary>Asks for a sync once the changes stop coming (2 s).</summary>
    public void RequestSync() => _debounce.Change(Debounce, Timeout.InfiniteTimeSpan);

    private async Task RunDebouncedAsync()
    {
        try
        {
            // Every setting change lands here; most do not touch the schedules, and listing the tasks is COM.
            if (CurrentSignature() == Volatile.Read(ref _syncedSignature))
                return;

            await SyncAsync();
        }
        catch (Exception ex)
        {
            _logging?.Error("Background task sync failed", ex);
        }
    }

    /// <summary>What a sync would aim for, as one string: equal strings mean nothing to do.</summary>
    private string CurrentSignature()
    {
        var exe = _exePath() ?? string.Empty;
        var wanted = _serviceRouteActive()
            ? []
            : Desired(_automation(), _startup(), exe, _sid, _customTaskExists).Select(pair => $"{pair.Key}={AutomationTaskXml.Fingerprint(pair.Value)}");
        return string.Join('|', wanted.Order(StringComparer.Ordinal));
    }

    /// <summary>The tasks the settings want, by task name. Pure: no machine access.</summary>
    /// <param name="customTaskExists">Whether the own task behind a timer still exists; a timer of a deleted task gets no scheduler task. Null counts every task as present.</param>
    internal static IReadOnlyDictionary<string, AutomationTaskRequest> Desired(
        AutomationSettings automation, StartupManagerSettings startup, string exePath, string sid,
        Func<string, bool>? customTaskExists = null)
    {
        var wanted = new Dictionary<string, AutomationTaskRequest>(StringComparer.Ordinal);
        if (!automation.BackgroundTasks)
            return wanted;

        var onlyOnAc = automation.Conditions.OnlyOnAc;

        void Add(string jobId, AutomationSchedule schedule)
        {
            if (schedule.Kind == ScheduleKind.Off || TaskSchedulerClient.TaskName(jobId, sid) is not { } name)
                return;

            wanted[name] = new AutomationTaskRequest(jobId, schedule, onlyOnAc, exePath, sid);
        }

        Add("scan", automation.ScanSchedule);
        if (automation.Update.Enabled)
            Add("update", automation.Update.Schedule);

        foreach (var plan in automation.CleanupPlans.Where(plan => plan.Enabled))
            Add("cleanup-" + plan.Id, plan.Schedule);

        foreach (var timer in automation.CustomTaskTimers.Where(timer => timer.Enabled && (customTaskExists?.Invoke(timer.TaskId) ?? true)))
            Add("task-" + timer.TaskId, timer.Schedule);

        if (startup.Pins.Count > 0)
            Add("startup-guard", new AutomationSchedule { Kind = ScheduleKind.AtLogon, LogonDelayMinutes = 1 });

        return wanted;
    }

    /// <summary>Makes the Task Scheduler match the settings. Safe to call at any time; one run at a time.</summary>
    public async Task SyncAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(SyncCore);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Deletes every task of the app for this user (reset, background tasks off).</summary>
    public async Task RemoveAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                var failed = false;
                foreach (var task in _client.ListOwn())
                    failed |= !_client.Delete(task.Name);

                SetError(failed ? "Some background tasks could not be removed." : null);
                Volatile.Write(ref _syncedSignature, null);
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    private void SyncCore()
    {
        var exe = _exePath();
        var settings = _automation();
        var signature = CurrentSignature();

        // The service owns every schedule: leftover tasks would run each job a second time.
        var wanted = _serviceRouteActive() || string.IsNullOrEmpty(exe)
            ? new Dictionary<string, AutomationTaskRequest>()
            : new Dictionary<string, AutomationTaskRequest>(Desired(settings, _startup(), exe, _sid, _customTaskExists));

        if (string.IsNullOrEmpty(exe) && settings.BackgroundTasks && !_serviceRouteActive())
        {
            SetError("The path of the running app is unknown.");
            Volatile.Write(ref _syncedSignature, null);
            return;
        }

        var existing = _client.ListOwn().ToDictionary(task => task.Name, StringComparer.Ordinal);
        string? error = null;

        foreach (var (name, request) in wanted)
        {
            if (existing.TryGetValue(name, out var current)
                && AutomationTaskXml.ReadFingerprint(current.Xml) == AutomationTaskXml.Fingerprint(request))
            {
                continue;
            }

            if (!_client.Upsert(name, AutomationTaskXml.Build(request, _now()), out var upsertError))
                error = upsertError ?? "A background task could not be created.";
        }

        foreach (var name in existing.Keys.Where(name => !wanted.ContainsKey(name)))
        {
            if (!_client.Delete(name))
                error ??= "An old background task could not be removed.";
        }

        SetError(error);
        Volatile.Write(ref _syncedSignature, error is null ? signature : null);
    }

    private void SetError(string? error)
    {
        var previous = Interlocked.Exchange(ref _lastError, error);
        if (previous != error)
        {
            if (error is not null)
                _logging?.Warn($"Background tasks: {error}");

            LastErrorChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        _debounce.Dispose();
        _gate.Dispose();
    }
}
