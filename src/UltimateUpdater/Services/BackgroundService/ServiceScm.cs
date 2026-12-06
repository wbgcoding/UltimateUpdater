using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The Service Control Manager, called directly (no <c>sc.exe</c>: a child process looked up by name is exactly
/// what an elevated process must not start). Every call names the one service it is about; the definition comes
/// from <see cref="ServiceRegistration"/>, never from a caller.
/// </summary>
internal sealed class ScmServiceManager : IServiceManager
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerCreateService = 0x0002;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint Delete = 0x00010000;
    private const uint ServiceAllAccess = 0xF01FF;

    private const uint ServiceWin32OwnProcess = 0x10;
    private const uint ServiceAutoStart = 0x2;
    private const uint ServiceErrorNormal = 0x1;

    private const uint ConfigDescription = 1;
    private const uint ConfigFailureActions = 2;
    private const uint ConfigDelayedAutoStart = 3;
    private const uint ConfigRequiredPrivileges = 6;

    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorServiceNotActive = 1062;
    private const int ErrorServiceAlreadyRunning = 1056;
    private const int ErrorServiceMarkedForDelete = 1072;

    private const int ActionNone = 0;
    private const int ActionRestart = 1;
    private const uint ControlStop = 1;
    private const uint StateStopped = 1;
    private const uint StateRunning = 4;

    public ServiceInfo Query(string name)
    {
        try
        {
            using var manager = Open(ScManagerConnect);
            using var service = OpenService(manager, name, ServiceQueryConfig);
            if (service.IsInvalid)
            {
                return Marshal.GetLastWin32Error() == ErrorServiceDoesNotExist
                    ? new ServiceInfo(ServiceLookup.Missing, null)
                    : new ServiceInfo(ServiceLookup.Unknown, null);
            }

            return new ServiceInfo(ServiceLookup.Found, ReadBinaryPath(service));
        }
        catch (Win32Exception)
        {
            return new ServiceInfo(ServiceLookup.Unknown, null);
        }
    }

    /// <summary>The process id of the running service, or null when it is not running or cannot be asked; a caller that talks to the service checks the other end of its pipe against this.</summary>
    internal int? RunningProcessId(string name)
    {
        try
        {
            using var manager = Open(ScManagerConnect);
            using var service = OpenService(manager, name, ServiceQueryStatus);
            if (service.IsInvalid)
                return null;

            var size = Marshal.SizeOf<ServiceStatusProcess>();
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryServiceStatusEx(service, 0, buffer, (uint)size, out _))
                    return null;

                var status = Marshal.PtrToStructure<ServiceStatusProcess>(buffer);
                return status.CurrentState == StateRunning && status.ProcessId != 0 ? (int)status.ProcessId : null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    public bool CreateOrReconfigure(ServiceDefinition definition, out string? error)
    {
        error = null;
        try
        {
            using var manager = Open(ScManagerConnect | ScManagerCreateService);
            using var service = OpenService(manager, definition.Name, ServiceAllAccess);
            if (service.IsInvalid)
            {
                if (Marshal.GetLastWin32Error() != ErrorServiceDoesNotExist)
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                using var created = CreateService(
                    manager, definition.Name, definition.DisplayName, ServiceAllAccess, ServiceWin32OwnProcess,
                    ServiceAutoStart, ServiceErrorNormal, definition.BinaryPath, null, IntPtr.Zero, null, null, null);
                if (created.IsInvalid)
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                Configure(created, definition);
                return true;
            }

            // An existing one (an older copy, another folder) is brought to this definition, never left as it is.
            if (!ChangeServiceConfig(
                    service, ServiceWin32OwnProcess, ServiceAutoStart, ServiceErrorNormal, definition.BinaryPath, null,
                    IntPtr.Zero, null, "LocalSystem", null, definition.DisplayName))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            Configure(service, definition);
            return true;
        }
        catch (Win32Exception ex)
        {
            error = $"Windows refused the service change (code {ex.NativeErrorCode}).";
            return false;
        }
    }

    public bool Start(string name, out string? error)
    {
        error = null;
        try
        {
            using var manager = Open(ScManagerConnect);
            using var service = OpenService(manager, name, ServiceStart);
            if (service.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            if (!StartService(service, 0, IntPtr.Zero) && Marshal.GetLastWin32Error() != ErrorServiceAlreadyRunning)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            return true;
        }
        catch (Win32Exception ex)
        {
            error = $"Windows did not start the service (code {ex.NativeErrorCode}).";
            return false;
        }
    }

    public bool StopAndDelete(string name, TimeSpan stopWait, out string? error)
    {
        error = null;
        try
        {
            using var manager = Open(ScManagerConnect);
            using var service = OpenService(manager, name, ServiceStop | ServiceQueryStatus | Delete);
            if (service.IsInvalid)
            {
                // Already gone is the wanted end state.
                if (Marshal.GetLastWin32Error() == ErrorServiceDoesNotExist)
                    return true;

                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            if (!ControlService(service, ControlStop, out _))
            {
                var code = Marshal.GetLastWin32Error();
                if (code != ErrorServiceNotActive)
                    throw new Win32Exception(code);
            }

            var deadline = DateTime.UtcNow + stopWait;
            while (QueryServiceStatus(service, out var status) && status.CurrentState != StateStopped
                   && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(250);
            }

            if (!DeleteService(service) && Marshal.GetLastWin32Error() != ErrorServiceMarkedForDelete)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            return true;
        }
        catch (Win32Exception ex)
        {
            error = $"Windows did not remove the service (code {ex.NativeErrorCode}).";
            return false;
        }
    }

    private static void Configure(ScHandle service, ServiceDefinition definition)
    {
        var description = Marshal.StringToHGlobalUni(definition.Description);
        var privileges = Marshal.StringToHGlobalUni(string.Join('\0', definition.RequiredPrivileges) + "\0\0");
        var actions = Marshal.AllocHGlobal(Marshal.SizeOf<ScAction>() * 3);
        var failure = IntPtr.Zero;
        var delayed = IntPtr.Zero;
        var descriptionBlock = IntPtr.Zero;
        var privilegeBlock = IntPtr.Zero;
        try
        {
            descriptionBlock = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(descriptionBlock, description);
            Apply(service, ConfigDescription, descriptionBlock);

            delayed = Marshal.AllocHGlobal(sizeof(int));
            Marshal.WriteInt32(delayed, 1);
            Apply(service, ConfigDelayedAutoStart, delayed);

            privilegeBlock = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(privilegeBlock, privileges);
            Apply(service, ConfigRequiredPrivileges, privilegeBlock);

            // Restart after a minute, twice; a third failure is left alone so a crash loop is not hidden.
            var size = Marshal.SizeOf<ScAction>();
            Marshal.StructureToPtr(new ScAction(ActionRestart, 60_000), actions, false);
            Marshal.StructureToPtr(new ScAction(ActionRestart, 60_000), actions + size, false);
            Marshal.StructureToPtr(new ScAction(ActionNone, 0), actions + (2 * size), false);
            failure = Marshal.AllocHGlobal(Marshal.SizeOf<FailureActions>());
            Marshal.StructureToPtr(
                new FailureActions { ResetPeriod = 86_400, Actions = 3, ActionList = actions }, failure, false);
            Apply(service, ConfigFailureActions, failure);
        }
        finally
        {
            Marshal.FreeHGlobal(description);
            Marshal.FreeHGlobal(privileges);
            Marshal.FreeHGlobal(actions);
            FreeIfSet(failure);
            FreeIfSet(delayed);
            FreeIfSet(descriptionBlock);
            FreeIfSet(privilegeBlock);
        }
    }

    private static void FreeIfSet(IntPtr block)
    {
        if (block != IntPtr.Zero)
            Marshal.FreeHGlobal(block);
    }

    private static void Apply(ScHandle service, uint level, IntPtr block)
    {
        if (!ChangeServiceConfig2(service, level, block))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static ScHandle Open(uint access)
    {
        var handle = OpenSCManager(null, null, access);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        return handle;
    }

    private static string? ReadBinaryPath(ScHandle service)
    {
        QueryServiceConfig(service, IntPtr.Zero, 0, out var needed);
        if (needed is 0 or > 8192)
            return null;

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!QueryServiceConfig(service, buffer, needed, out _))
                return null;

            var config = Marshal.PtrToStructure<QueryConfig>(buffer);
            return config.BinaryPathName == IntPtr.Zero ? null : Marshal.PtrToStringUni(config.BinaryPathName);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct ScAction(int type, uint delay)
    {
        public readonly int Type = type;
        public readonly uint Delay = delay;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FailureActions
    {
        public uint ResetPeriod;
        public IntPtr RebootMessage;
        public IntPtr Command;
        public uint Actions;
        public IntPtr ActionList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryConfig
    {
        public uint ServiceType;
        public uint StartType;
        public uint ErrorControl;
        public IntPtr BinaryPathName;
        public IntPtr LoadOrderGroup;
        public uint TagId;
        public IntPtr Dependencies;
        public IntPtr ServiceStartName;
        public IntPtr DisplayName;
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

    private sealed class ScHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private ScHandle() : base(true)
        {
        }

        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ScHandle OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ScHandle OpenService(ScHandle manager, string name, uint access);

    [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ScHandle CreateService(
        ScHandle manager, string name, string displayName, uint access, uint serviceType, uint startType,
        uint errorControl, string binaryPath, string? loadOrderGroup, IntPtr tagId, string? dependencies,
        string? startName, string? password);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig(
        ScHandle service, uint serviceType, uint startType, uint errorControl, string? binaryPath,
        string? loadOrderGroup, IntPtr tagId, string? dependencies, string? startName, string? password,
        string? displayName);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2(ScHandle service, uint level, IntPtr info);

    [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfig(ScHandle service, IntPtr buffer, uint size, out uint needed);

    [DllImport("advapi32.dll", EntryPoint = "QueryServiceStatus", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(ScHandle service, out ServiceStatus status);

    [DllImport("advapi32.dll", EntryPoint = "QueryServiceStatusEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(ScHandle service, int infoLevel, IntPtr buffer, uint size, out uint needed);

    [DllImport("advapi32.dll", EntryPoint = "StartServiceW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartService(ScHandle service, uint argc, IntPtr argv);

    [DllImport("advapi32.dll", EntryPoint = "ControlService", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(ScHandle service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", EntryPoint = "DeleteService", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteService(ScHandle service);

    [DllImport("advapi32.dll", EntryPoint = "CloseServiceHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
