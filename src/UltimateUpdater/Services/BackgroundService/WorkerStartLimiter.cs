using System.Diagnostics;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// Keeps the service from being used as an endless source of elevated processes: per account (SID) at most one worker
/// is alive, and after a start the next one waits <see cref="Cooldown"/>. A start is reserved before it is made, so two
/// requests at once cannot both pass; a start that fails holds the account only for the short <see cref="FailureCooldown"/>
/// (nothing ran, so no worker to wait for), so a refused start cannot be retried in a tight loop.
/// </summary>
internal sealed class WorkerStartLimiter(Func<DateTimeOffset> clock, Func<int, DateTimeOffset, bool> isAlive)
{
    internal static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);

    /// <summary>The wait after a start that failed or was refused: short, because no process came of it.</summary>
    internal static readonly TimeSpan FailureCooldown = TimeSpan.FromSeconds(10);

    /// <summary>A pid counts as the worker only while its process began no later than the start was recorded (a reused pid begins later).</summary>
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _bySid = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Entry(int ProcessId, DateTimeOffset At, bool Failed = false);

    internal WorkerStartLimiter()
        : this(() => DateTimeOffset.UtcNow, IsProcessOfStart)
    {
    }

    /// <summary>True (and the start is reserved) when the account may have a worker started now.</summary>
    internal bool TryReserve(string sid)
    {
        lock (_gate)
        {
            var now = clock();
            if (_bySid.TryGetValue(sid, out var last))
            {
                // pending start of a concurrent request
                if (last.ProcessId == 0)
                    return false;

                if (last.Failed)
                {
                    if (now - last.At < FailureCooldown)
                        return false;
                }
                else if (now - last.At < Cooldown || isAlive(last.ProcessId, last.At))
                {
                    return false;
                }
            }

            _bySid[sid] = new Entry(0, now);
            return true;
        }
    }

    /// <summary>Records the outcome of a reserved start.</summary>
    internal void Complete(string sid, LaunchResult result)
    {
        lock (_gate)
        {
            if (result.Started)
                _bySid[sid] = new Entry(result.ProcessId, clock());
            else
                _bySid[sid] = new Entry(-1, clock(), Failed: true);
        }
    }

    private static bool IsProcessOfStart(int processId, DateTimeOffset startedAt)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && process.StartTime.ToUniversalTime() <= startedAt.UtcDateTime + StartTolerance;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
