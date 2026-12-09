using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The service's control vocabulary, decided without any Windows call so it can be tested on its own. One request is
/// one line of JSON, <c>{"verb":"ping"}</c>, <c>{"verb":"start-worker","pipeName":"...","jobId":"..."}</c> or
/// <c>{"verb":"startup-impact"}</c>; anything else is refused. A line that is too long or not JSON gets no answer at
/// all. The caller is already known to be one of the account's own copies of the exe (see
/// <see cref="ServiceControlServer"/>) and its config is what <see cref="Respond"/> checks a request against.
/// </summary>
internal static partial class ServiceControlProtocol
{
    internal const string PipeName = "UltimateUpdater.Service.v1";

    /// <summary>The switch that tells a started worker it was started by the service and may only do what the account's config allows.</summary>
    internal const string ViaServiceArgument = "--via-service";

    internal const int MaxLineBytes = 16 * 1024;

    /// <summary>The longest answer line a client reads: room for the 2000 programs of a startup impact answer. Requests stay at <see cref="MaxLineBytes"/>.</summary>
    internal const int MaxAnswerBytes = 2 * 1024 * 1024;

    internal static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    internal const string VerbPing = "ping";
    internal const string VerbStartWorker = "start-worker";
    internal const string VerbStartupImpact = "startup-impact";

    internal const string ErrorRefused = "refused";
    internal const string ErrorNoAdmin = "no-admin";
    internal const string ErrorUnsafeEnvironment = "unsafe-environment";
    internal const string ErrorNoSession = "no-session";
    internal const string ErrorFailed = "failed";
    internal const string ErrorBusy = "busy";
    internal const string ErrorNotAvailable = "not-available";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    [GeneratedRegex(@"^UltimateUpdater-elevated-[0-9a-f]{32}\z")]
    private static partial Regex WorkerPipePattern();

    /// <summary>The name of the app's own pipe for one elevated worker; the worker connects back to it.</summary>
    internal static bool IsWorkerPipeName(string? name) => name is not null && WorkerPipePattern().IsMatch(name);

    /// <summary>The program version the service answers a ping with.</summary>
    internal static string Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0";

    /// <summary>What an answer is built from: who asked, what their config says, and how a worker would be started.</summary>
    /// <param name="Config">The protected config of the caller's account.</param>
    /// <param name="ClientPid">The process id read off the pipe, never from the request.</param>
    /// <param name="StartWorker">Starts the elevated worker for (pipe name, client pid); the real one needs a session.</param>
    /// <param name="Sid">The caller's account, read off the pipe's client token, never from the request.</param>
    /// <param name="ReadImpact">Reads the startup measurement of one account (read-only); null where the service has no reader.</param>
    internal sealed record Caller(
        ServiceConfig Config, int ClientPid, Func<string, int, LaunchResult> StartWorker,
        string? Sid = null, Func<string, StartupImpactSnapshot?>? ReadImpact = null);

    internal sealed class Request
    {
        public string? Verb { get; set; }
        public string? PipeName { get; set; }
        public string? JobId { get; set; }
    }

    internal sealed class Answer
    {
        public bool Ok { get; set; }
        public string? Version { get; set; }
        public int? Pid { get; set; }
        public string? Error { get; set; }

        /// <summary>Answer to <c>startup-impact</c> only.</summary>
        public StartupImpactSnapshot? StartupImpact { get; set; }
    }

    /// <summary>
    /// The one answer line for <paramref name="line"/>, or null when the connection is to be closed without one
    /// (a line over <see cref="MaxLineBytes"/>, or text that is not a request).
    /// </summary>
    internal static string? Respond(string line, Caller caller)
    {
        if (Encoding.UTF8.GetByteCount(line) > MaxLineBytes)
            return null;

        Request? request;
        try
        {
            request = JsonSerializer.Deserialize<Request>(line, Json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (request?.Verb is null)
            return null;

        return Serialize(request.Verb switch
        {
            VerbPing => new Answer { Ok = true, Version = Version },
            VerbStartWorker => StartWorker(request, caller),
            VerbStartupImpact => StartupImpact(caller),
            _ => Error(ErrorRefused),
        });
    }

    /// <summary>
    /// The startup measurement of the caller's own account. Read-only and without any input from the request: the
    /// account is the pipe client's token user, the folder is fixed.
    /// </summary>
    private static Answer StartupImpact(Caller caller)
    {
        if (caller.Sid is null || caller.ReadImpact is null)
            return Error(ErrorNotAvailable);

        try
        {
            return caller.ReadImpact(caller.Sid) is { } snapshot
                ? new Answer { Ok = true, StartupImpact = snapshot }
                : Error(ErrorNotAvailable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Error(ErrorFailed);
        }
    }

    private static Answer StartWorker(Request request, Caller caller)
    {
        if (!IsWorkerPipeName(request.PipeName) || request.JobId is null || !AdminAllowed(request.JobId, caller.Config))
            return Error(ErrorRefused);

        var result = caller.StartWorker(request.PipeName!, caller.ClientPid);
        return result.Started ? new Answer { Ok = true, Pid = result.ProcessId } : Error(ErrorFor(result.Reason));
    }

    /// <summary>The answer code a refused start is reported under; the reason itself stays in the service log.</summary>
    internal static string ErrorFor(NotStarted reason) => reason switch
    {
        NotStarted.NoAdmin => ErrorNoAdmin,
        NotStarted.UnsafeEnvironment => ErrorUnsafeEnvironment,
        NotStarted.NoSession => ErrorNoSession,
        NotStarted.Busy => ErrorBusy,
        _ => ErrorFailed,
    };

    /// <summary>
    /// True when the job is in the account's config in Automatic mode and its type is covered by the admin scope:
    /// <c>update</c> by <c>Updates</c>, a cleanup plan by at least one cleanup row, an own task by at least one pinned
    /// task. The scan and the startup guard never use administrator rights.
    /// </summary>
    internal static bool AdminAllowed(string jobId, ServiceConfig config)
    {
        if (!config.Jobs.Any(job => string.Equals(job.JobId, jobId, StringComparison.Ordinal) && job.Mode == AutomationMode.Automatic))
            return false;

        var scope = config.AdminScope;
        if (jobId == "update")
            return scope.Updates;

        if (jobId.StartsWith("cleanup-", StringComparison.Ordinal))
            return scope.CleanupRowIds.Count > 0;

        return jobId.StartsWith("task-", StringComparison.Ordinal) && scope.CustomTasks.Count > 0;
    }

    /// <summary>
    /// One line from a pipe, at most <see cref="MaxLineBytes"/> bytes: null for none, an empty one or a longer one (the
    /// read stops as soon as the limit is passed, whatever the peer keeps sending). Both ends read this way.
    /// </summary>
    internal static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellation, int maxBytes = MaxLineBytes)
    {
        var collected = new List<byte>();
        var buffer = new byte[512];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellation);
            if (read == 0)
                return null;

            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == (byte)'\n')
                    return collected.Count == 0 ? null : Encoding.UTF8.GetString([.. collected]).TrimEnd('\r');

                collected.Add(buffer[i]);
                if (collected.Count > maxBytes)
                    return null;
            }
        }
    }

    internal static string Serialize(Answer answer) => JsonSerializer.Serialize(answer, Json);

    internal static Answer? ParseAnswer(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<Answer>(line, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string BuildRequest(string verb, string? pipeName = null, string? jobId = null) =>
        JsonSerializer.Serialize(new Request { Verb = verb, PipeName = pipeName, JobId = jobId }, Json);

    private static Answer Error(string code) => new() { Error = code };
}
