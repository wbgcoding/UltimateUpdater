using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Startup;

internal sealed partial class ServiceReader
{
    private const uint ScManagerEnumerateService = 0x0004;
    private const int ScEnumProcessInfo = 0;
    private const uint ServiceWin32 = 0x0030;
    private const uint ServiceStateAll = 0x0003;
    private const uint ServiceRunning = 0x0004;
    private const int ErrorMoreData = 234;
    private const int StatusBufferSize = 256 * 1024;
    private const int MaxEnumerationRounds = 64;

    private readonly record struct RunningService(string Name, uint Type);

    private List<RunningService> ReadRunningServices(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new List<RunningService>();
        using var manager = OpenSCManager(IntPtr.Zero, IntPtr.Zero, ScManagerEnumerateService);
        if (manager.IsInvalid)
        {
            _logging.Warn($"Startup services: could not open the service manager (Win32 error {Marshal.GetLastPInvokeError()}).");
            return result;
        }

        // SCM fills at most one 256 KiB buffer per call; the resume handle continues where the last call stopped.
        var buffer = Marshal.AllocHGlobal(StatusBufferSize);
        try
        {
            uint resume = 0;
            var size = Marshal.SizeOf<EnumServiceStatusProcess>();
            for (var round = 0; round < MaxEnumerationRounds; round++)
            {
                var complete = EnumServicesStatusEx(manager, ScEnumProcessInfo, ServiceWin32, ServiceStateAll, buffer,
                    StatusBufferSize, out _, out var count, ref resume, IntPtr.Zero);
                var error = complete ? 0 : Marshal.GetLastPInvokeError();
                if (!complete && error != ErrorMoreData)
                {
                    _logging.Warn($"Startup services: service status enumeration failed (Win32 error {error}).");
                    return result;
                }

                if (count > StatusBufferSize / size)
                {
                    _logging.Warn("Startup services: the service manager returned an invalid status count.");
                    return result;
                }

                for (var i = 0; i < (int)count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var status = Marshal.PtrToStructure<EnumServiceStatusProcess>(IntPtr.Add(buffer, i * size));
                    if (status.Status.CurrentState == ServiceRunning &&
                        ReadServiceName(buffer, status.ServiceName, (int)count * size) is { } name)
                    {
                        result.Add(new RunningService(name, status.Status.ServiceType));
                    }
                }

                if (complete || count == 0)
                    return result;
            }

            _logging.Warn("Startup services: service status enumeration stopped after too many rounds.");
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? ReadServiceName(IntPtr buffer, IntPtr name, int recordsLength)
    {
        const int MaxServiceName = 256;
        var offset = name.ToInt64()-buffer.ToInt64();
        if (offset < recordsLength || offset >= StatusBufferSize || offset % sizeof(char) != 0)
            return null;

        var length = Math.Min((StatusBufferSize-(int)offset) / sizeof(char), MaxServiceName + 1);
        for (var i = 0; i < length; i++)
        {
            if (Marshal.ReadInt16(name, i * sizeof(char)) == 0)
                return i == 0 ? null : Marshal.PtrToStringUni(name, i);
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumServiceStatusProcess
    {
        public IntPtr ServiceName;
        public IntPtr DisplayName;
        public ServiceStatusProcess Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    private sealed class SafeServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeServiceHandle() : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", ExactSpelling = true, SetLastError = true)]
    private static extern SafeServiceHandle OpenSCManager(IntPtr machineName, IntPtr databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", EntryPoint = "EnumServicesStatusExW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusEx(SafeServiceHandle manager, int infoLevel, uint serviceType,
        uint serviceState, IntPtr services, uint bufferSize, out uint bytesNeeded, out uint servicesReturned,
        ref uint resumeHandle, IntPtr groupName);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
