using System.Runtime.InteropServices;

namespace UltimateUpdater.Services.Platform;

/// <summary>
/// Windows' efficiency mode ("EcoQoS") for a process: its threads run on the efficient cores at a low clock, so
/// background work does not compete with what the user is doing. Best effort everywhere: an older build that
/// refuses the call just keeps the below-normal priority the caller already set.
/// </summary>
internal static class ProcessPowerThrottling
{
    private const int ProcessPowerThrottlingClass = 4;
    private const uint CurrentVersion = 1;
    private const uint ExecutionSpeed = 0x1;
    private const uint ProcessModeBackgroundBegin = 0x00100000;
    private const uint ProcessModeBackgroundEnd = 0x00200000;

    private static int _failureLogged;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    /// <summary>Turns efficiency mode on for <paramref name="process"/> (a handle with PROCESS_SET_INFORMATION).
    /// False when the system refuses; said once, never thrown.</summary>
    public static bool TryEnable(SafeHandle process, LoggingService? logging)
    {
        try
        {
            var state = new PowerThrottlingState { Version = CurrentVersion, ControlMask = ExecutionSpeed, StateMask = ExecutionSpeed };
            if (SetProcessInformation(process, ProcessPowerThrottlingClass, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>()))
                return true;

            LogFailureOnce(logging, $"error {Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or ObjectDisposedException)
        {
            LogFailureOnce(logging, ex.GetType().Name);
        }

        return false;
    }

    /// <summary>Puts this whole process into background mode (low CPU, I/O and memory priority). Used only by a
    /// run that has no window; pair with <see cref="ExitProcessBackgroundMode"/>.</summary>
    public static bool EnterProcessBackgroundMode() => SetPriorityClass(GetCurrentProcess(), ProcessModeBackgroundBegin);

    public static bool ExitProcessBackgroundMode() => SetPriorityClass(GetCurrentProcess(), ProcessModeBackgroundEnd);

    private static void LogFailureOnce(LoggingService? logging, string reason)
    {
        if (Interlocked.Exchange(ref _failureLogged, 1) == 0)
            logging?.Info($"Efficiency mode for a background tool was refused ({reason}); only the lower priority applies.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        SafeHandle process, int informationClass, ref PowerThrottlingState information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
