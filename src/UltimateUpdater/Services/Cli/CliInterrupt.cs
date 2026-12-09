using System.Runtime.InteropServices;

namespace UltimateUpdater.Services.Cli;

/// <summary>
/// Turns Ctrl+C, Ctrl+Break and a closing console into a cancelled token for a command line run, so a scan, an install or
/// a cleanup stops through its own cancellation (child tools are killed, the elevated helper is told) instead of the
/// process being cut off in the middle of a step. A second Ctrl+C while the run winds down does nothing more: the token
/// is cancelled once, and the run ends as soon as its current step returns.
/// </summary>
public sealed class CliInterrupt : IDisposable
{
    private const uint CtrlC = 0;
    private const uint CtrlBreak = 1;
    private const uint CtrlClose = 2;
    private const uint CtrlLogoff = 5;
    private const uint CtrlShutdown = 6;

    private delegate bool HandlerRoutine(uint ctrlType);

    private readonly CancellationTokenSource _source = new();

    // Kept in a field: the native side holds only a function pointer, and a collected delegate would crash the process.
    private readonly HandlerRoutine? _handler;

    /// <summary>Registers the handler with the console. <paramref name="register"/> is false in tests, which call
    /// <see cref="Handle"/> directly.</summary>
    public CliInterrupt(bool register = true)
    {
        if (!register)
            return;

        _handler = Handle;
        if (!SetConsoleCtrlHandler(_handler, true))
            _handler = null;
    }

    /// <summary>Cancelled when the user pressed Ctrl+C or Ctrl+Break, or the console is closing.</summary>
    public CancellationToken Token => _source.Token;

    /// <summary>
    /// The console's control event. Ctrl+C and Ctrl+Break are taken over (true: the default "end the process" does not
    /// run); a closing console, logoff and shutdown only cancel, and the system ends the process afterwards as it would.
    /// </summary>
    internal bool Handle(uint ctrlType)
    {
        if (ctrlType is not (CtrlC or CtrlBreak or CtrlClose or CtrlLogoff or CtrlShutdown))
            return false;

        try
        {
            _source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run already ended and disposed this: nothing left to stop.
        }

        return ctrlType is CtrlC or CtrlBreak;
    }

    public void Dispose()
    {
        if (_handler is not null)
            _ = SetConsoleCtrlHandler(_handler, false);

        _source.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleCtrlHandler(HandlerRoutine handler, [MarshalAs(UnmanagedType.Bool)] bool add);
}
