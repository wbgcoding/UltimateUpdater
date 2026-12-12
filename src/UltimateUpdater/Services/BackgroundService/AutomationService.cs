using System.Diagnostics;
using System.ServiceProcess;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The Windows service shell. It only wakes scheduled runs: the work is a <see cref="ServiceScheduler"/> that asks
/// the account's own session to start the installed exe, and nothing a job does ever runs inside this process.
/// Without a scheduler (no trusted folder to work from) it stays up and idle so the Service Control Manager does
/// not report a crash loop.
/// </summary>
internal sealed class AutomationService : ServiceBase
{
    internal const string Name = "UltimateUpdaterService";

    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(10);

    private readonly ServiceScheduler? _scheduler;
    private readonly ServiceControlServer? _control;
    private readonly ServiceLog _log;
    private CancellationTokenSource? _cancellation;
    private Task? _loop;

    internal AutomationService(ServiceScheduler? scheduler, ServiceLog log, ServiceControlServer? control = null)
    {
        _scheduler = scheduler;
        _control = control;
        _log = log;
        ServiceName = Name;
        CanHandleSessionChangeEvent = true;
        CanShutdown = true;
        CanPauseAndContinue = false;
    }

    protected override void OnStart(string[] args)
    {
        // Low CPU and I/O priority for everything the service does; a run in a user's session has its own.
        LowerPriority(
            ProcessPowerThrottling.EnterProcessBackgroundMode,
            () => Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal,
            () => _log.Warn("The priority could not be lowered."));

        if (_scheduler is null)
        {
            _log.Warn("Started without a trusted service folder; idle.");
            return;
        }

        // A process that already holds the control pipe's name stops the service: it must not be mistaken for it.
        if (_control is not null && !_control.TryStart())
            throw new InvalidOperationException("The control pipe could not be created as its first instance.");

        _cancellation = new CancellationTokenSource();
        _loop = Task.Run(() => _scheduler.RunAsync(_cancellation.Token));
        _log.Info("Started.");
    }

    /// <summary>
    /// Background mode first, the class after it: beginning background mode resets the reported priority class to Normal
    /// (while the low CPU, memory and I/O priority stay in force), so a class set before it would never show in Task
    /// Manager. Setting BelowNormal afterwards keeps the background I/O priority and reports the class that was meant.
    /// </summary>
    internal static void LowerPriority(Func<bool> enterBackgroundMode, Action setBelowNormal, Action onFailure)
    {
        enterBackgroundMode();

        try
        {
            setBelowNormal();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            onFailure();
        }
    }

    protected override void OnStop() => Halt("Stopped.");

    protected override void OnShutdown() => Halt("Stopped for shutdown.");

    protected override void OnSessionChange(SessionChangeDescription change)
    {
        if (change.Reason != SessionChangeReason.SessionLogon || _scheduler is null || _cancellation is not { } cancellation)
            return;

        _ = Task.Run(() => _scheduler.CheckAfterLogonAsync(cancellation.Token));
    }

    private void Halt(string message)
    {
        try
        {
            _cancellation?.Cancel();
            _loop?.Wait(StopWait);
        }
        catch (AggregateException)
        {
            // the loop ends by cancellation
        }
        finally
        {
            _control?.Dispose();
            _log.Info(message);
            _log.Flush();
        }
    }
}
