using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UltimateUpdater.Services.Automation;

/// <summary>When the current Windows session was signed in to, for the "at sign-in" schedule.</summary>
internal static class SessionInfo
{
    private static readonly Lazy<DateTimeOffset> Cached = new(Read);

    /// <summary>Read once per process: the session's sign-in time from the terminal services, else the start of this
    /// session's <c>explorer.exe</c>, else the boot time.</summary>
    public static DateTimeOffset LogonTime() => Cached.Value;

    private static DateTimeOffset Read()
    {
        try
        {
            if (FromSessionInfo() is { } logon)
                return logon;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException or OverflowException)
        {
            // fall through to the next source
        }

        try
        {
            if (FromExplorer() is { } started)
                return started;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // fall through to the boot time
        }

        return DateTimeOffset.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
    }

    private static DateTimeOffset? FromExplorer()
    {
        var sessionId = Process.GetCurrentProcess().SessionId;
        DateTimeOffset? earliest = null;
        foreach (var process in Process.GetProcessesByName("explorer"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != sessionId)
                        continue;
                    var started = new DateTimeOffset(process.StartTime);
                    if (earliest is null || started < earliest)
                        earliest = started;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // exited meanwhile or not readable
                }
            }
        }

        return earliest;
    }

    private const int WtsSessionInfo = 24;
    private const int LogonTimeOffset = 200;
    private const int WtsInfoSize = 216;

    private static DateTimeOffset? FromSessionInfo()
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, unchecked((uint)-1), WtsSessionInfo, out var buffer, out var bytes))
            return null;

        try
        {
            if (bytes < WtsInfoSize)
                return null;

            var fileTime = Marshal.ReadInt64(buffer, LogonTimeOffset);
            if (fileTime <= 0)
                return null;

            return new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)).ToLocalTime();
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(
        IntPtr server, uint sessionId, int infoClass, out IntPtr buffer, out uint bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
