using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// Starts the installed exe in an account's own session: <c>"&lt;image&gt;" --background &lt;jobId&gt;</c>, with that
/// account's token, never the service's. The image is the service's own file (pinned and checked like every elevated
/// start), the job id must pass the same parser the started copy uses, and the token's account must equal the account
/// the config belongs to. A session is picked only among active ones, the console session first.
/// </summary>
internal sealed class SessionLauncher(IWtsLayer wts, string imagePath, ServiceLog log, Func<string, IDisposable?>? pinImage = null)
    : ISessionLauncher
{
    private readonly Func<string, IDisposable?> _pinImage = pinImage ?? PinTrustedImage;

    /// <summary>The session the account is signed in to: the console session when it is theirs, else their first active one.</summary>
    internal uint? PickSession(string sid)
    {
        var active = wts.ActiveSessions();
        if (wts.ConsoleSession() is { } console && active.Contains(console)
            && string.Equals(wts.UserSid(console), sid, StringComparison.OrdinalIgnoreCase))
        {
            return console;
        }

        foreach (var id in active)
        {
            if (string.Equals(wts.UserSid(id), sid, StringComparison.OrdinalIgnoreCase))
                return id;
        }

        return null;
    }

    public ServiceSession? FindSession(string sid) =>
        PickSession(sid) is { } id ? new ServiceSession(wts.LogonTime(id)) : null;

    public bool Launch(string sid, string jobId)
    {
        var session = PickSession(sid);
        if (session is null)
            return false;

        var result = Launch(session.Value, sid, jobId);
        if (!result.Started)
            log.Warn($"The job '{jobId}' was not started in session {session}: {result.Reason}.");

        return result.Started;
    }

    /// <summary>Starts the background copy for one job in the given session; nothing is started on any refusal.</summary>
    internal LaunchResult Launch(uint sessionId, string expectedSid, string jobId)
    {
        if (!ServiceConfigValidator.IsJobId(jobId))
            return LaunchResult.Refused(NotStarted.BadJobId);

        return Start(sessionId, expectedSid, SessionToken.User, $"\"{imagePath}\" {BackgroundLaunch.Argument} {jobId}", checkEnvironment: false);
    }

    /// <summary>True when the account <paramref name="sid"/> is the one signed in to the session.</summary>
    internal bool SessionBelongsTo(uint sessionId, string sid) =>
        string.Equals(wts.UserSid(sessionId), sid, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Starts the elevated worker for the account's app copy: <c>"&lt;image&gt;" --elevated-worker &lt;pipe&gt; &lt;clientPid&gt;
    /// --via-service</c> with the account's linked administrator token, in the caller's session. The environment must be
    /// free of runtime load variables, since no consent prompt stands between the user's own registry and an elevated process.
    /// </summary>
    internal LaunchResult StartWorker(uint sessionId, string expectedSid, string pipeName, int clientPid)
    {
        if (!ServiceControlProtocol.IsWorkerPipeName(pipeName) || clientPid <= 0)
            return LaunchResult.Refused(NotStarted.BadJobId);

        var commandLine = $"\"{imagePath}\" {ElevationService.WorkerArgument} {pipeName} {clientPid} {ServiceControlProtocol.ViaServiceArgument}";
        return Start(sessionId, expectedSid, SessionToken.LinkedAdmin, commandLine, checkEnvironment: true);
    }

    /// <summary>Common start: the image is pinned and trusted for the whole call, then the layer starts it.</summary>
    internal LaunchResult Start(uint sessionId, string expectedSid, SessionToken token, string commandLine, bool checkEnvironment)
    {
        if (!ServiceConfigStore.IsSid(expectedSid))
            return LaunchResult.Refused(NotStarted.SidMismatch);

        if (!string.Equals(wts.UserSid(sessionId), expectedSid, StringComparison.OrdinalIgnoreCase))
            return LaunchResult.Refused(NotStarted.SidMismatch);

        using var pin = _pinImage(imagePath);
        if (pin is null)
            return LaunchResult.Refused(NotStarted.UntrustedImage);

        var folder = Path.GetDirectoryName(imagePath) ?? string.Empty;
        return wts.Start(new WtsStartRequest(sessionId, expectedSid, token, imagePath, commandLine, folder, checkEnvironment));
    }

    /// <summary>The image held open (no writers) after it passed the trust check, or null.</summary>
    private static IDisposable? PinTrustedImage(string path)
    {
        FileStream? pin = null;
        try
        {
            pin = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (ElevatedPathTrust.IsTrustedLocation(path, pin))
                return pin;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // an image that cannot be pinned is not started
        }

        pin?.Dispose();
        return null;
    }
}

/// <summary>The real Windows session layer: WTS enumeration, token duplication and the one process start.</summary>
internal sealed class WtsApi : IWtsLayer
{
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint BelowNormalPriorityClass = 0x00004000;
    private const uint CreateNoWindow = 0x08000000;
    private const int LogonTimeOffset = 200;

    public IReadOnlyList<uint> ActiveSessions()
    {
        var found = new List<uint>();
        if (!WtsNative.WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var list, out var count))
            return found;

        try
        {
            var size = Marshal.SizeOf<WtsNative.SessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WtsNative.SessionInfo>(list + (i * size));
                if (info.State == WtsNative.WtsActive)
                    found.Add(info.SessionId);
            }
        }
        finally
        {
            WtsNative.WTSFreeMemory(list);
        }

        return found;
    }

    public uint? ConsoleSession()
    {
        var id = WtsNative.WTSGetActiveConsoleSessionId();
        return id == WtsNative.NoActiveConsoleSession ? null : id;
    }

    public string? UserSid(uint sessionId)
    {
        if (!WtsNative.WTSQueryUserToken(sessionId, out var token))
            return null;

        using (token)
            return SidOf(token);
    }

    public DateTimeOffset? LogonTime(uint sessionId)
    {
        if (!WtsNative.WTSQuerySessionInformation(IntPtr.Zero, sessionId, WtsNative.WtsSessionInfoClass, out var buffer, out var bytes))
            return null;

        try
        {
            if (bytes < LogonTimeOffset + sizeof(long))
                return null;

            var fileTime = Marshal.ReadInt64(buffer, LogonTimeOffset);
            return fileTime > 0 ? DateTimeOffset.FromFileTime(fileTime) : null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
        finally
        {
            WtsNative.WTSFreeMemory(buffer);
        }
    }

    public LaunchResult Start(WtsStartRequest request)
    {
        SafeAccessTokenHandle? query = null, primary = null, admin = null;
        IntPtr environment = IntPtr.Zero, commandLine = IntPtr.Zero, desktop = IntPtr.Zero;
        try
        {
            if (!WtsNative.WTSQueryUserToken(request.SessionId, out query))
                return LaunchResult.Refused(NotStarted.NoSession);

            if (!WtsNative.DuplicateTokenEx(
                    query, WtsNative.MaximumAllowed, IntPtr.Zero, WtsNative.SecurityImpersonation, WtsNative.PrimaryToken, out primary))
            {
                return LaunchResult.Refused(NotStarted.Failed);
            }

            // The account is checked on the token that is actually used, not only on what the session list said.
            if (!string.Equals(SidOf(primary), request.ExpectedSid, StringComparison.OrdinalIgnoreCase))
                return LaunchResult.Refused(NotStarted.SidMismatch);

            var token = primary;
            if (request.Token == SessionToken.LinkedAdmin)
            {
                admin = LinkedAdminToken(primary);
                if (admin is null)
                    return LaunchResult.Refused(NotStarted.NoAdmin);

                if (!string.Equals(SidOf(admin), request.ExpectedSid, StringComparison.OrdinalIgnoreCase))
                    return LaunchResult.Refused(NotStarted.SidMismatch);

                token = admin;
            }

            if (!WtsNative.CreateEnvironmentBlock(out environment, token, false))
                return LaunchResult.Refused(NotStarted.Failed);

            if (request.CheckEnvironment && EnvironmentNames.Blocked(ReadEntries(environment)).Count > 0)
                return LaunchResult.Refused(NotStarted.UnsafeEnvironment);

            commandLine = Marshal.StringToHGlobalUni(request.CommandLine);
            desktop = Marshal.StringToHGlobalUni(@"winsta0\default");
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = desktop };

            if (!StartAsUser(token, request.ApplicationName, commandLine, environment, request.WorkingDirectory, ref startup, out var info))
                return LaunchResult.Refused(NotStarted.Failed);

            WtsNative.CloseHandle(info.Thread);
            WtsNative.CloseHandle(info.Process);
            return new LaunchResult(info.ProcessId, NotStarted.None);
        }
        finally
        {
            if (environment != IntPtr.Zero)
                WtsNative.DestroyEnvironmentBlock(environment);

            if (commandLine != IntPtr.Zero)
                Marshal.FreeHGlobal(commandLine);

            if (desktop != IntPtr.Zero)
                Marshal.FreeHGlobal(desktop);

            admin?.Dispose();
            primary?.Dispose();
            query?.Dispose();
        }
    }

    /// <summary>The account's full-administrator token as a primary token; null for a standard account or when the token is not split.</summary>
    private static SafeAccessTokenHandle? LinkedAdminToken(SafeAccessTokenHandle token)
    {
        var buffer = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            if (!WtsNative.GetTokenInformation(token, WtsNative.TokenElevationTypeClass, buffer, sizeof(int), out _)
                || Marshal.ReadInt32(buffer) != WtsNative.ElevationTypeLimited)
            {
                return null;
            }

            if (!WtsNative.GetTokenInformation(token, WtsNative.TokenLinkedTokenClass, buffer, IntPtr.Size, out _))
                return null;

            using var linked = new SafeAccessTokenHandle(Marshal.ReadIntPtr(buffer));
            return WtsNative.DuplicateTokenEx(
                linked, WtsNative.MaximumAllowed, IntPtr.Zero, WtsNative.SecurityImpersonation, WtsNative.PrimaryToken, out var primary)
                ? primary
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? SidOf(SafeAccessTokenHandle token)
    {
        try
        {
            using var identity = new WindowsIdentity(token.DangerousGetHandle());
            return identity.User?.Value;
        }
        catch (Exception ex) when (ex is ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>The "NAME=value" entries of a Unicode environment block (double-null terminated).</summary>
    private static List<string> ReadEntries(IntPtr block)
    {
        var entries = new List<string>();
        var at = block;
        while (Marshal.PtrToStringUni(at) is { Length: > 0 } entry)
        {
            entries.Add(entry);
            at += (entry.Length + 1) * sizeof(char);
        }

        return entries;
    }

    // The only place a process is started with another token. The application name is the service's own image, so
    // the command line cannot make Windows search for or pick another file.
    [DllImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUser(
        SafeAccessTokenHandle token, string applicationName, IntPtr commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags,
        IntPtr environment, string currentDirectory, ref StartupInfo startupInfo, out ProcessInfo processInfo);

    private static bool StartAsUser(
        SafeAccessTokenHandle token, string image, IntPtr commandLine, IntPtr environment, string workingDirectory,
        ref StartupInfo startup, out ProcessInfo info) =>
        CreateProcessAsUser(
            token, image, commandLine, IntPtr.Zero, IntPtr.Zero, false,
            CreateUnicodeEnvironment | BelowNormalPriorityClass | CreateNoWindow,
            environment, workingDirectory, ref startup, out info);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, ReservedBytes;
        public IntPtr Reserved2, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }
}
