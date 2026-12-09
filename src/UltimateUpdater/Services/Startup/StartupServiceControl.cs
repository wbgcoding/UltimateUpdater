using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Startup;

/// <summary>What the elevated startup worker may do to a service, nothing more.</summary>
internal interface IStartupServiceControl
{
    void SetStartType(string name, StartupServiceStartType startType);

    void Start(string name);

    /// <summary>The services that depend on <paramref name="name"/> and are not stopped right now.</summary>
    IReadOnlyList<string> RunningDependents(string name);

    void Stop(string name);
}

/// <summary>
/// Service Control Manager calls for the startup worker. Every call opens the service by name with the least access it
/// needs; a failure is a <see cref="Win32Exception"/> whose message is the Windows text of the error.
/// </summary>
internal sealed class StartupServiceControl : IStartupServiceControl
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceEnumerateDependents = 0x0008;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint NoChange = 0xFFFFFFFF;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceStateAll = 3;
    private const uint ServiceStopped = 1;
    private const int ServiceConfigDelayedAutoStartInfo = 3;
    private const int ErrorMoreData = 234;

    private const uint AutoStart = 2;
    private const uint DemandStart = 3;
    private const uint DisabledStart = 4;

    public void SetStartType(string name, StartupServiceStartType startType)
    {
        var (start, delayed) = startType switch
        {
            StartupServiceStartType.Automatic => (AutoStart, false),
            StartupServiceStartType.AutomaticDelayed => (AutoStart, true),
            StartupServiceStartType.Manual => (DemandStart, false),
            StartupServiceStartType.Disabled => (DisabledStart, false),
            _ => throw new ArgumentOutOfRangeException(nameof(startType)),
        };

        using var service = Open(name, ServiceChangeConfig | ServiceQueryConfig);
        if (!ChangeServiceConfigW(service, NoChange, start, NoChange, null, null, IntPtr.Zero, null, null, null, null))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        // The delayed flag is its own setting; it is always written so a switch away from "delayed" clears it.
        var info = new DelayedAutoStartInfo { Delayed = delayed && start == AutoStart };
        if (!ChangeServiceConfig2W(service, ServiceConfigDelayedAutoStartInfo, ref info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Start(string name)
    {
        using var service = Open(name, ServiceStart | ServiceQueryStatus);
        if (!StartServiceW(service, 0, IntPtr.Zero))
        {
            var error = Marshal.GetLastWin32Error();
            const int AlreadyRunning = 1056;
            if (error != AlreadyRunning)
                throw new Win32Exception(error);
        }
    }

    public IReadOnlyList<string> RunningDependents(string name)
    {
        using var service = Open(name, ServiceEnumerateDependents);
        if (EnumDependentServicesW(service, ServiceStateAll, IntPtr.Zero, 0, out var needed, out _))
            return [];

        var probeError = Marshal.GetLastWin32Error();
        if (probeError != ErrorMoreData || needed == 0)
            throw new Win32Exception(probeError);

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumDependentServicesW(service, ServiceStateAll, buffer, needed, out _, out var count))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var result = new List<string>();
            var size = Marshal.SizeOf<EnumServiceStatus>();
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<EnumServiceStatus>(buffer + (i * size));
                if (item.Status.CurrentState != ServiceStopped && item.ServiceName is { Length: > 0 } dependent)
                    result.Add(dependent);
            }

            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Stop(string name)
    {
        using var service = Open(name, ServiceStop | ServiceQueryStatus);
        if (!ControlService(service, ServiceControlStop, out var status))
        {
            var error = Marshal.GetLastWin32Error();
            const int NotActive = 1062;
            if (error != NotActive)
                throw new Win32Exception(error);

            return;
        }

        // Waits a short while so a dependent that is stopped first is really down before its provider is stopped.
        var until = Environment.TickCount64 + 30_000;
        while (status.CurrentState != ServiceStopped && Environment.TickCount64 < until)
        {
            Thread.Sleep(250);
            if (!QueryServiceStatus(service, out status))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static ServiceHandle Open(string name, uint access)
    {
        using var manager = OpenSCManagerW(null, null, ScManagerConnect);
        if (manager.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var service = OpenServiceW(manager, name, access);
        if (service.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        return service;
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DelayedAutoStartInfo
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool Delayed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EnumServiceStatus
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string ServiceName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string DisplayName;

        public ServiceStatus Status;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ServiceHandle OpenServiceW(ServiceHandle manager, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfigW(ServiceHandle service, uint serviceType, uint startType, uint errorControl,
        string? binaryPath, string? loadOrderGroup, IntPtr tagId, string? dependencies, string? account, string? password,
        string? displayName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2W(ServiceHandle service, int infoLevel, ref DelayedAutoStartInfo info);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(ServiceHandle service, uint argumentCount, IntPtr arguments);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(ServiceHandle service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDependentServicesW(ServiceHandle service, uint state, IntPtr buffer, uint bufferSize,
        out uint bytesNeeded, out uint count);
}
