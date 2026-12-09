using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Processes;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The app's side of the service's control pipe. Before a byte is sent the other end is checked: the process serving
/// the pipe must be the one the Service Control Manager reports for the service, and it must run this very exe, so a
/// process that squatted the name is never handed a request. Used only by an unattended <c>--background</c> copy.
/// </summary>
internal sealed class ServiceControlClient(
    Func<int?> servicePid, Func<int, string?> imageOf, string ownImage, LoggingService logging,
    string pipeName = ServiceControlProtocol.PipeName)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The client of the installed service: the pid comes from the SCM, the images from Windows.</summary>
    internal static ServiceControlClient Default(LoggingService logging) => new(
        () => new ScmServiceManager().RunningProcessId(AutomationService.Name), ProcessImage.TryGetPath,
        Environment.ProcessPath ?? string.Empty, logging);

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

    /// <summary>The server of the pipe is the running service and runs this same exe.</summary>
    private bool IsGenuineService(NamedPipeClientStream pipe)
    {
        if (!ServicePipeNative.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverPid)
            || servicePid() is not { } expected || expected != (int)serverPid)
        {
            return false;
        }

        return string.Equals(imageOf((int)serverPid), ownImage, StringComparison.OrdinalIgnoreCase);
    }
}
