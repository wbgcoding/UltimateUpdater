using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using UltimateUpdater.Models;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The app's side of the service's control pipe. Before a byte is sent the other end is checked: the process serving
/// the pipe must be the one the Service Control Manager reports for the service, and it must run this very exe, so a
/// process that squatted the name is never handed a request. Used only by an unattended <c>--background</c> copy.
/// </summary>
/// <remarks>
/// The image of the service is read from the Service Control Manager's configuration of the service, not from the
/// process: a standard token may not open a LocalSystem process at all (access denied), which would refuse the genuine
/// service for exactly the unattended copy this check serves. The pid match ties the pipe to that service entry.
/// </remarks>
internal sealed class ServiceControlClient(
    Func<int?> servicePid, Func<string?> serviceBinaryPath, string ownImage, LoggingService logging,
    string pipeName = ServiceControlProtocol.PipeName)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The client of the installed service: the pid and the binary path both come from the SCM.</summary>
    internal static ServiceControlClient Default(LoggingService logging) => new(
        () => new ScmServiceManager().RunningProcessId(AutomationService.Name), ScmBinaryPath,
        Environment.ProcessPath ?? string.Empty, logging);

    /// <summary>The binary path the SCM holds for the service (readable with a standard token), or null.</summary>
    private static string? ScmBinaryPath()
    {
        var info = new ScmServiceManager().Query(AutomationService.Name);
        return info.Lookup == ServiceLookup.Found ? info.BinaryPath : null;
    }

    /// <summary>
    /// The route an <see cref="Elevation.ElevatedHost"/> uses for an automatic job: ask the service to start the elevated
    /// worker for <paramref name="jobId"/> and return its process id, or null when the service did not.
    /// </summary>
    internal static Func<string, CancellationToken, Task<int?>> RouteFor(string jobId, LoggingService logging)
    {
        var client = Default(logging);
        return (workerPipe, cancellation) => client.StartWorkerAsync(workerPipe, jobId, cancellation);
    }

    /// <summary>The program version the service reports, or null when it did not answer as the genuine service.</summary>
    internal async Task<string?> PingAsync(CancellationToken cancellation) =>
        (await AskAsync(ServiceControlProtocol.BuildRequest(ServiceControlProtocol.VerbPing), cancellation))?.Version;

    /// <summary>
    /// The startup measurement of the signed-in account as the service reads it (no prompt), or null when the service
    /// did not answer or could not read it.
    /// </summary>
    internal async Task<StartupImpactSnapshot?> StartupImpactAsync(CancellationToken cancellation)
    {
        var answer = await AskAsync(ServiceControlProtocol.BuildRequest(ServiceControlProtocol.VerbStartupImpact), cancellation);
        if (answer is { Ok: true, StartupImpact: { } snapshot })
            return snapshot;

        if (answer is not null)
            logging.Info($"The service gave no startup impact ({answer.Error ?? "no reason"}).");

        return null;
    }

    /// <summary>Asks for the elevated worker of one job; the answer's process id, or null (the reason is logged).</summary>
    internal async Task<int?> StartWorkerAsync(string workerPipeName, string jobId, CancellationToken cancellation)
    {
        var request = ServiceControlProtocol.BuildRequest(ServiceControlProtocol.VerbStartWorker, workerPipeName, jobId);
        var answer = await AskAsync(request, cancellation);
        if (answer is null)
            return null;

        if (answer.Ok && answer.Pid is > 0)
            return answer.Pid;

        logging.Info($"The service did not start the elevated worker ({answer.Error ?? "no reason"}).");
        return null;
    }

    private async Task<ServiceControlProtocol.Answer?> AskAsync(string request, CancellationToken cancellation)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            connect.CancelAfter(ConnectTimeout);
            await pipe.ConnectAsync(connect.Token);

            if (!IsGenuineService(pipe))
            {
                logging.Warn("The service pipe is not served by the service; no request was sent.");
                return null;
            }

            using var answerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            answerTimeout.CancelAfter(AnswerTimeout);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), answerTimeout.Token);
            await pipe.FlushAsync(answerTimeout.Token);

            var line = await ServiceControlProtocol.ReadLineAsync(pipe, answerTimeout.Token, ServiceControlProtocol.MaxAnswerBytes);
            return line is { Length: > 0 } ? ServiceControlProtocol.ParseAnswer(line) : null;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException
                                      or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException)
        {
            logging.Info($"The service did not answer: {ex.GetType().Name}.");
            return null;
        }
    }

    /// <summary>The server of the pipe is the running service and the service is this same exe.</summary>
    private bool IsGenuineService(NamedPipeClientStream pipe) =>
        ServicePipeNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverPid)
        && IsGenuine((int)serverPid, servicePid, serviceBinaryPath, ownImage);

    /// <summary>
    /// True only when the pipe's server pid equals the pid the SCM reports for the running service AND the SCM's binary
    /// path for that service is exactly this program's image started as the service host. Any value that cannot be read
    /// (service not running, configuration unreadable) refuses.
    /// </summary>
    internal static bool IsGenuine(int serverPid, Func<int?> servicePid, Func<string?> serviceBinaryPath, string ownImage) =>
        servicePid() is { } expected && expected == serverPid
        && ServiceRegistration.RunsImage(serviceBinaryPath(), ownImage);
}
