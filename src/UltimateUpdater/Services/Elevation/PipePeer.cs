using System.IO.Pipes;

namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// Who is on the other end of a worker pipe. The elevated worker authenticates its server here.
/// Pipe names are enumerable by any process running as this user, and when the app gives up on a name it
/// becomes free again while the worker is still connecting, so "I connected to the name I was given"
/// proves nothing on its own.
/// </summary>
internal static class PipePeer
{
    // DllImport rather than LibraryImport: the source generator would require unsafe code to be enabled
    // for the whole assembly, which is a poor trade for one call.
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(
        uint desiredAccess, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        Microsoft.Win32.SafeHandles.SafeProcessHandle process, uint desiredAccess,
        out Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token);

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;

    /// <summary>The process id of the server this worker authenticated, or 0 before that happened.</summary>
    private static int _authenticatedServerProcessId;

    /// <summary>
    /// The SID of the account the authenticated server (the app that started this worker) runs as, or null when it
    /// cannot be read. Differs from the worker's own account when the elevation went through another administrator
    /// account (over-the-shoulder), which is the case a per-account job must not answer for.
    /// </summary>
    public static string? ServerSid()
    {
        var pid = Volatile.Read(ref _authenticatedServerProcessId);
        return pid <= 0 ? null : SidOfProcess(pid);
    }

    /// <summary>The user SID of a process's token, or null when the process or its token cannot be opened.</summary>
    internal static string? SidOfProcess(int pid)
    {
        try
        {
            using var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
            if (process.IsInvalid || !OpenProcessToken(process, TokenQuery, out var token))
                return null;

            using (token)
            {
                // A TOKEN_USER is the SID pointer plus attributes followed by the SID itself, well under 1 KB.
                const int size = 512;
                var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
                try
                {
                    if (!UltimateUpdater.Services.BackgroundService.WtsNative.GetTokenInformation(token, TokenUserClass, buffer, size, out _))
                        return null;

                    var sidPointer = System.Runtime.InteropServices.Marshal.ReadIntPtr(buffer);
                    return new System.Security.Principal.SecurityIdentifier(sidPointer).Value;
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception
                                      or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>True when the pipe is served by the process that started this worker, and that process is
    /// this same program.</summary>
    public static bool IsExpectedServer(NamedPipeClientStream pipe, int expectedServerProcessId)
    {
        try
        {
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var serverProcessId)
                || serverProcessId != (uint)expectedServerProcessId)
                return false;

            // The id alone is not enough: if the app died, Windows can hand its number to the next
            // process, and nothing here holds a handle that would keep it reserved. The server must
            // also BE this same program.
            using var server = System.Diagnostics.Process.GetProcessById((int)serverProcessId);
            var expected = string.Equals(server.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
            if (expected)
                Volatile.Write(ref _authenticatedServerProcessId, (int)serverProcessId);

            return expected;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException
                                      or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
