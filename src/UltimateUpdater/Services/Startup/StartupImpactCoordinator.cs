using System.IO;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.Startup;

/// <summary>How a measurement with the elevated worker ended.</summary>
internal enum StartupImpactOutcome
{
    Measured,
    Declined,
    Failed,
}

/// <summary>The part of the elevated session the coordinator needs, so it can be driven by a fake.</summary>
internal interface IStartupImpactHost
{
    bool IsRunning { get; }

    bool WasDeclined { get; }

    /// <summary>True when the running worker was started by the background service: it runs only what the protected config allows, so a read-along job would be refused.</summary>
    bool IsServiceSession { get; }

    /// <summary>Runs the "autostart-impact" job with an empty payload; <paramref name="allowStart"/> false never raises a prompt.</summary>
    Task<bool> RunAsync(object payload, Func<string, bool> onLine, bool allowStart, CancellationToken cancellationToken);
}

/// <summary>The real session: a read-only, non-exclusive job on the shared elevated worker.</summary>
internal sealed class ElevatedStartupImpactHost(ElevatedHost host) : IStartupImpactHost
{
    public bool IsRunning => host.IsRunning;

    public bool WasDeclined => host.WasDeclined;

    public bool IsServiceSession => host.IsServiceSession;

    public Task<bool> RunAsync(object payload, Func<string, bool> onLine, bool allowStart, CancellationToken cancellationToken) =>
        host.RunAsync(StartupImpactWorker.JobKind, payload, onLine, cancellationToken, exclusive: false, allowStart: allowStart);
}

/// <summary>
/// Keeps the startup impact figures the Startup window shows. Three ways in, all ending in the same cache file: the
/// service answers by itself (no prompt), the button measures through the elevated worker (one prompt), and a
/// session that is already elevated for something else reads along once per boot (no extra prompt, never a reason to
/// start the helper). A failing read is logged and changes nothing else.
/// </summary>
internal sealed class StartupImpactCoordinator(
    StartupImpactStore store, LoggingService logging, Func<DateTimeOffset> now, Func<DateTimeOffset> lastBootUtc)
{
    private static readonly JsonSerializerOptions WorkerJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly object _gate = new();
    private CachedStartupImpact? _cached;
    private bool _loaded;
    private bool _piggybackTried;

    /// <summary>Raised after a new measurement was stored (on whatever thread finished it).</summary>
    internal event Action? Changed;

    /// <summary>The newest measurement the app holds, from memory or the cache file; null when none.</summary>
    internal CachedStartupImpact? Cached
    {
        get
        {
            lock (_gate)
            {
                if (!_loaded)
                {
                    _cached = store.Load();
                    _loaded = true;
                }

                return _cached;
            }
        }
    }

    /// <summary>True when there is no measurement or the stored one is older than the current boot.</summary>
    internal bool NeedsMeasurement => NeedsMeasurementAt(Cached, lastBootUtc());

    internal static bool NeedsMeasurementAt(CachedStartupImpact? cached, DateTimeOffset lastBoot) =>
        cached is null || cached.MeasuredUtc < lastBoot;

    /// <summary>The impact of an executable: from the stored figures, or not measured.</summary>
    internal StartupImpact ImpactOf(string? executablePath) =>
        Cached is { } cached
            ? StartupImpactCalculator.Calculate(executablePath, AveragesOf(cached))
            : StartupImpact.NotMeasured;

    internal static Dictionary<string, StartupImpactAverage> AveragesOf(CachedStartupImpact cached)
    {
        var averages = new Dictionary<string, StartupImpactAverage>(StringComparer.Ordinal);
        foreach (var item in cached.Items)
            averages[item.Path] = new StartupImpactAverage(item.CpuMs, item.DiskBytes);

        return averages;
    }

    /// <summary>Asks the service (no prompt); true when it answered and the figures were stored.</summary>
    internal async Task<bool> RefreshFromServiceAsync(
        Func<CancellationToken, Task<StartupImpactSnapshot?>> read, CancellationToken cancellationToken)
    {
        try
        {
            return Accept(await read(cancellationToken));
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
        {
            logging.Info($"Startup impact through the service failed: {ex.GetType().Name}.");
            return false;
        }
    }

    /// <summary>The button: one job on the elevated worker, raising the prompt when the helper is not running yet.</summary>
    internal async Task<StartupImpactOutcome> MeasureWithWorkerAsync(IStartupImpactHost host, CancellationToken cancellationToken)
    {
        var snapshot = await RunAsync(host, allowStart: true, cancellationToken);
        if (snapshot is null)
            return host.WasDeclined ? StartupImpactOutcome.Declined : StartupImpactOutcome.Failed;

        return Accept(snapshot) ? StartupImpactOutcome.Measured : StartupImpactOutcome.Failed;
    }

    /// <summary>
    /// Reads along in a session that is already elevated: only when the helper runs, only when the stored figures are
    /// older than this boot, and at most once per run of the app. Never raises a prompt, never throws. A service-started
    /// session is skipped without using up the attempt (the service refuses the job; a later prompt session may read along).
    /// </summary>
    internal async Task PiggybackAsync(IStartupImpactHost host, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_piggybackTried || !host.IsRunning || host.IsServiceSession)
                return;

            _piggybackTried = true;
        }

        try
        {
            if (!NeedsMeasurement)
                return;

            Accept(await RunAsync(host, allowStart: false, cancellationToken));
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
        {
            logging.Info($"Startup impact read along failed: {ex.GetType().Name}.");
        }
    }

    private async Task<StartupImpactSnapshot?> RunAsync(IStartupImpactHost host, bool allowStart, CancellationToken cancellationToken)
    {
        StartupImpactSnapshot? snapshot = null;
        var ran = await host.RunAsync(new { }, line =>
        {
            InstallProgressMessage? message = null;
            try
            {
                message = JsonSerializer.Deserialize<InstallProgressMessage>(line, WorkerJson);
            }
            catch (JsonException)
            {
                // a malformed worker line is ignored, never fatal
            }

            if (message is { Type: "result", SourceId: StartupWorker.SourceId, ItemId: "impact", Success: true })
                snapshot = message.StartupImpact;

            return message?.Type != "done";
        }, allowStart, cancellationToken);

        if (!ran)
            logging.Info("Startup impact: the elevated read did not run.");

        return ran ? snapshot : null;
    }

    /// <summary>Stores a snapshot; false (nothing stored) for none, or one that holds neither a program nor a boot time.</summary>
    internal bool Accept(StartupImpactSnapshot? snapshot)
    {
        if (snapshot is null)
            return false;

        var cached = new CachedStartupImpact
        {
            MeasuredUtc = now(),
            LastBootMs = snapshot.LastBootMs is > 0 ? snapshot.LastBootMs : null,
            Items = StartupImpactStore.Clean(snapshot.Items ?? []),
        };

        if (cached.Items.Count == 0 && cached.LastBootMs is null)
        {
            logging.Info("Startup impact: the read found no measurement.");
            return false;
        }

        lock (_gate)
        {
            _cached = cached;
            _loaded = true;
        }

        store.Save(cached);
        Changed?.Invoke();
        return true;
    }
}
