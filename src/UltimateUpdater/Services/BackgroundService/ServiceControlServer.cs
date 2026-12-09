using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Processes;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The service's control pipe. Only the account's own copies of this exe, running in a session of that account, may
/// ask; every other connection is closed without an answer and leaves one log line (never the request text). The
/// pipe is created with FILE_FLAG_FIRST_PIPE_INSTANCE, so a process that already holds the name stops the service
/// instead of being served by it, and it refuses network clients. Its ACL admits SYSTEM and the interactive users
/// only; the checks below are what narrows that to one account at a time.
/// </summary>
internal sealed class ServiceControlServer : IDisposable
{
    private const int MaxServing = 8;

    /// <summary>The questions the server asks about a client; the real ones talk to Windows, a test injects its own.</summary>
    /// <param name="ExpectedImage">The service's own image; a client must run exactly this file.</param>
    internal sealed record Hooks(
        string ExpectedImage,
        Func<int, string?> ImageOf,
        Func<string, ServiceConfig?> ConfigOf,
        Func<int, uint?> SessionOf,
        Func<uint, string, bool> SessionBelongsTo,
        Func<uint, string, string, int, LaunchResult> StartWorker,
        Func<string, StartupImpactSnapshot?>? ImpactOf = null)
    {
        internal static Hooks For(string image, ServiceConfigStore store, SessionLauncher launcher) => new(
            image, ProcessImage.TryGetPath, store.LoadOneReadOnly, SessionOfProcess, launcher.SessionBelongsTo, launcher.StartWorker,
            StartupImpactReader.ReadFor);

        private static uint? SessionOfProcess(int pid) =>
            pid > 0 && ServicePipeNative.ProcessIdToSessionId((uint)pid, out var session) ? session : null;
    }

    private readonly Hooks _hooks;
    private readonly ServiceLog _log;
    private readonly string _pipeName;
    private readonly PipeSecurity _security;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _serving = new(MaxServing, MaxServing);
    private readonly WorkerStartLimiter _limiter;
    private Task? _loop;

    internal ServiceControlServer(
        Hooks hooks, ServiceLog log, string pipeName = ServiceControlProtocol.PipeName, PipeSecurity? security = null,
        WorkerStartLimiter? limiter = null)
    {
        _hooks = hooks;
        _log = log;
        _limiter = limiter ?? new WorkerStartLimiter();
        _pipeName = pipeName;
        _security = security ?? DefaultSecurity();
    }

    /// <summary>SYSTEM full, the interactive users read and write (no right to create another instance), nobody else.</summary>
    internal static PipeSecurity DefaultSecurity()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return security;
    }

    /// <summary>Creates the first pipe instance and starts serving; false (logged) when the name is already taken or cannot be created.</summary>
    internal bool TryStart()
    {
        var first = CreateInstance(first: true);
        if (first is null)
            return false;

        _loop = Task.Run(() => AcceptAsync(first, _stop.Token));
        return true;
    }

    private NamedPipeServerStream? CreateInstance(bool first)
    {
        var descriptor = _security.GetSecurityDescriptorBinaryForm();
        var pin = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
        try
        {
            var attributes = new ServicePipeNative.SecurityAttributes
            {
                Length = Marshal.SizeOf<ServicePipeNative.SecurityAttributes>(),
                SecurityDescriptor = pin.AddrOfPinnedObject(),
                InheritHandle = false,
            };

            var openMode = ServicePipeNative.AccessDuplex | ServicePipeNative.FlagOverlapped
                | (first ? ServicePipeNative.FlagFirstPipeInstance : 0);
            var pipeMode = ServicePipeNative.ModeByte | ServicePipeNative.ModeWait | ServicePipeNative.ModeRejectRemoteClients;
            var handle = ServicePipeNative.CreateNamedPipe(
                @"\\.\pipe\" + _pipeName, openMode, pipeMode, ServicePipeNative.MaxInstances, 4096, 4096, 0, ref attributes);
            if (handle.IsInvalid)
            {
                _log.Error(first
                    ? $"The control pipe could not be created (error {Marshal.GetLastWin32Error()}); another process may hold its name."
                    : $"A control pipe instance could not be created (error {Marshal.GetLastWin32Error()}).");
                return null;
            }

            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            pin.Free();
        }
    }

    private async Task AcceptAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await _serving.WaitAsync(stop);
                await pipe.WaitForConnectionAsync(stop);
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                return;
            }
            catch (IOException)
            {
                // A client that left before it was accepted. The next instance is made BEFORE the broken one is closed:
                // with no instance alive for a moment, another process could create the name and be served as the
                // service. When no instance can be made, the loop stops (and says so) instead of waiting on a dead one.
                var again = CreateInstance(first: false);
                pipe.Dispose();
                _serving.Release();
                if (again is null)
                {
                    _log.Error("The control pipe stopped accepting clients.");
                    return;
                }

                pipe = again;
                continue;
            }

            var served = pipe;
            _ = Task.Run(async () =>
            {
                try
                {
                    await ServeAsync(served, stop);
                }
                finally
                {
                    _serving.Release();
                }
            }, CancellationToken.None);

            var next = CreateInstance(first: false);
            if (next is null)
            {
                _log.Error("The control pipe stopped accepting clients.");
                return;
            }

            pipe = next;
        }

        pipe.Dispose();
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        try
        {
            using (pipe)
            {
                var pid = ClientProcessId(pipe);
                if (pid <= 0)
                {
                    _log.Warn("Control pipe: a client was closed, its process could not be read.");
                    return;
                }

                // The image is checked before a byte is read: a stranger's program gets nothing, not even a refusal.
                if (!string.Equals(_hooks.ImageOf(pid), _hooks.ExpectedImage, StringComparison.OrdinalIgnoreCase))
                {
                    _log.Warn($"Control pipe: a client was closed, process {pid} is not this program.");
                    return;
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(ServiceControlProtocol.ReadTimeout);
                var line = await ServiceControlProtocol.ReadLineAsync(pipe, timeout.Token);
                if (line is null)
                {
                    _log.Warn($"Control pipe: the request of process {pid} was closed, it was too long, empty or late.");
                    return;
                }

                var sid = IdentifyClient(pipe);
                var config = sid is null ? null : _hooks.ConfigOf(sid);
                if (sid is null || config is null)
                {
                    _log.Warn($"Control pipe: a client was closed, process {pid} has no account with a config.");
                    return;
                }

                if (_hooks.SessionOf(pid) is not { } session || !_hooks.SessionBelongsTo(session, sid))
                {
                    _log.Warn($"Control pipe: a client was closed, process {pid} is not in a session of its account.");
                    return;
                }

                var caller = new ServiceControlProtocol.Caller(
                    config, pid, (pipeName, clientPid) => Started(StartLimited(session, sid, pipeName, clientPid), pid),
                    sid, _hooks.ImpactOf);
                var answer = ServiceControlProtocol.Respond(line, caller);
                if (answer is null)
                {
                    _log.Warn($"Control pipe: the request of process {pid} was closed, it is not a request.");
                    return;
                }

                var bytes = Encoding.UTF8.GetBytes(answer + "\n");
                await pipe.WriteAsync(bytes, timeout.Token);
                await pipe.FlushAsync(timeout.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException
                                      or InvalidOperationException or UnauthorizedAccessException)
        {
            _log.Warn("Control pipe: a client was closed after an error.");
        }
    }

    /// <summary>One live worker per account and a pause between starts, so a request loop cannot pile up elevated processes.</summary>
    private LaunchResult StartLimited(uint session, string sid, string pipeName, int clientPid)
    {
        if (!_limiter.TryReserve(sid))
            return LaunchResult.Refused(NotStarted.Busy);

        var result = LaunchResult.Refused(NotStarted.Failed);
        try
        {
            result = _hooks.StartWorker(session, sid, pipeName, clientPid);
        }
        finally
        {
            _limiter.Complete(sid, result);
        }

        return result;
    }

    private LaunchResult Started(LaunchResult result, int clientPid)
    {
        if (result.Started)
            _log.Info($"Control pipe: started the elevated worker {result.ProcessId} for process {clientPid}.");
        else
            _log.Warn($"Control pipe: the elevated worker for process {clientPid} was not started: {result.Reason}.");

        return result;
    }

    private static int ClientProcessId(NamedPipeServerStream pipe) =>
        ServicePipeNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) ? (int)pid : 0;

    /// <summary>The client's account, read from the pipe's client token; only possible after the client has sent something.</summary>
    private static string? IdentifyClient(NamedPipeServerStream pipe)
    {
        string? sid = null;
        pipe.RunAsClient(() => sid = WindowsIdentity.GetCurrent().User?.Value);
        return sid;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // the loop ends by cancellation
        }

        _stop.Dispose();
    }
}
