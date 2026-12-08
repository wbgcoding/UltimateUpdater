using System.IO;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>Reads the protected per-account configs (257).</summary>
internal interface IServiceConfigSource
{
    IReadOnlyList<ServiceUserConfig> LoadAll();
}

/// <summary>An account's interactive session as the service sees it.</summary>
/// <param name="LogonTime">When the account signed in, null when Windows does not say.</param>
internal sealed record ServiceSession(DateTimeOffset? LogonTime);

/// <summary>Finds an account's session and starts the installed exe in it (258).</summary>
internal interface ISessionLauncher
{
    /// <summary>The account's active session, or null when it has none (signed out, locked sessions count as active).</summary>
    ServiceSession? FindSession(string sid);

    /// <summary>Starts <c>--background &lt;jobId&gt;</c> in the account's session with the account's own token.</summary>
    bool Launch(string sid, string jobId);
}

/// <summary>
/// The service's wake-up loop: once a minute it decides, per account and job, whether a run is due and asks the
/// launcher to start the installed exe in that account's session. It never runs job content itself, and it does not
/// know what a job does: the started copy re-checks due-ness against the account's own state, so a job never runs
/// twice. A due job of an account with no session simply stays due until one signs in (plus the account's start delay).
/// </summary>
internal sealed class ServiceScheduler
{
    internal static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(60);

    /// <summary>A launch that failed is not tried again sooner than this, so a broken session is not hammered every minute.</summary>
    internal static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(10);

    private readonly IServiceConfigSource _config;
    private readonly ISessionLauncher _launcher;
    private readonly IServiceStateStore _store;
    private readonly TimeProvider _clock;
    private readonly ServiceLog _log;
    private readonly TimeZoneInfo _zone;
    private readonly object _gate = new();
    private readonly Dictionary<(string Sid, string JobId), DateTimeOffset> _lastFailure = [];
    private readonly ServiceState _state;

    public ServiceScheduler(
        IServiceConfigSource config, ISessionLauncher launcher, IServiceStateStore store, ServiceLog log,
        TimeProvider? clock = null, TimeZoneInfo? zone = null)
    {
        _config = config;
        _launcher = launcher;
        _store = store;
        _log = log;
        _clock = clock ?? TimeProvider.System;
        _zone = zone ?? TimeZoneInfo.Local;
        _state = store.Load();
    }

    /// <summary>Ticks every <see cref="TickInterval"/> until <paramref name="cancellation"/> fires.</summary>
    internal async Task RunAsync(CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(TickInterval, _clock);
        try
        {
            Tick();
            while (await timer.WaitForNextTickAsync(cancellation))
                Tick();
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>A sign-in happened: look again once the account's start delay is over (the tick holds its jobs until then).</summary>
    internal async Task CheckAfterLogonAsync(CancellationToken cancellation)
    {
        try
        {
            var minutes = SafeLoad().Select(user => Math.Clamp(user.Config.StartupDelayMinutes, 0, 60)).DefaultIfEmpty(0).Max();
            await Task.Delay(TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(5), _clock, cancellation);
            Tick();
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    /// <summary>One look at every account's jobs. Returns how many jobs were started.</summary>
    internal int Tick()
    {
        lock (_gate)
        {
            var users = SafeLoad();
            var now = _clock.GetUtcNow();
            var started = 0;
            var changed = false;

            foreach (var user in users)
            {
                var session = SafeFind(user.Sid);
                if (session is null)
                    continue;

                var hold = TimeSpan.FromMinutes(Math.Clamp(user.Config.StartupDelayMinutes, 0, 60));
                if (session.LogonTime is { } logon && now < logon + hold)
                    continue;

                foreach (var job in user.Config.Jobs)
                {
                    // The id ends up on a command line: only the shapes a background start accepts ever get that far.
                    if (!BackgroundLaunch.TryParse(["--background", job.JobId], out _))
                    {
                        _log.Warn("A configured job id was refused and never started.");
                        continue;
                    }

                    if (!IsDue(user.Sid, job, now, session.LogonTime) || RecentlyFailed(user.Sid, job.JobId, now))
                        continue;

                    if (SafeLaunch(user.Sid, job.JobId))
                    {
                        Wake(user.Sid, job.JobId, now);
                        started++;
                        changed = true;
                        _log.Info($"Started job '{job.JobId}' for an account.");
                    }
                    else
                    {
                        _lastFailure[(user.Sid, job.JobId)] = now;
                        _log.Warn($"Job '{job.JobId}' could not be started; trying again later.");
                    }
                }
            }

            changed |= Prune(users);
            if (changed)
                _store.Save(_state);

            return started;
        }
    }

    private bool IsDue(string sid, ServiceJob job, DateTimeOffset now, DateTimeOffset? logon)
    {
        DateTimeOffset? lastWake = _state.LastWake.TryGetValue(sid, out var jobs) && jobs.TryGetValue(job.JobId, out var woke) ? woke : null;
        return AutomationScheduleCalculator.IsDue(job.Schedule, lastWake, now, logon, _zone);
    }

    private bool RecentlyFailed(string sid, string jobId, DateTimeOffset now) =>
        _lastFailure.TryGetValue((sid, jobId), out var failed) && now - failed < RetryAfterFailure;

    private void Wake(string sid, string jobId, DateTimeOffset now)
    {
        if (!_state.LastWake.TryGetValue(sid, out var jobs))
            _state.LastWake[sid] = jobs = [];

        jobs[jobId] = now;
        _lastFailure.Remove((sid, jobId));
    }

    /// <summary>Forgets accounts and jobs that are no longer configured, so the state file stays small.</summary>
    private bool Prune(IReadOnlyList<ServiceUserConfig> users)
    {
        var changed = false;
        foreach (var sid in _state.LastWake.Keys.ToList())
        {
            var user = users.FirstOrDefault(candidate => string.Equals(candidate.Sid, sid, StringComparison.OrdinalIgnoreCase));
            if (user is null)
            {
                _state.LastWake.Remove(sid);
                changed = true;
                continue;
            }

            var jobs = _state.LastWake[sid];
            foreach (var jobId in jobs.Keys.ToList())
            {
                if (user.Config.Jobs.Any(job => job.JobId == jobId))
                    continue;

                jobs.Remove(jobId);
                changed = true;
            }
        }

        return changed;
    }

    private IReadOnlyList<ServiceUserConfig> SafeLoad()
    {
        try
        {
            return _config.LoadAll();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _log.Warn("The configuration could not be read: " + ex.GetType().Name);
            return [];
        }
    }

    private ServiceSession? SafeFind(string sid)
    {
        try
        {
            return _launcher.FindSession(sid);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            _log.Warn("A session lookup failed: " + ex.GetType().Name);
            return null;
        }
    }

    private bool SafeLaunch(string sid, string jobId)
    {
        try
        {
            return _launcher.Launch(sid, jobId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            _log.Warn("A launch threw: " + ex.GetType().Name);
            return false;
        }
    }
}
