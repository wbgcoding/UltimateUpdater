using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Elevation;

/// <summary>One instruction from the app, naming which handler should read the payload.</summary>
public sealed class ElevatedJob
{
    public string Id { get; set; } = string.Empty;

    /// <summary>"install", "uninstall-program", "uninstall-restore", "cleanup" (and its per-lane variants "cleanup-repair", "cleanup-diskcleanup",
    /// "cleanup-defrag", "cleanup-registry"), "cleanup-leftovers-quarantine" (the ticked leftover program folders in Program Files or ProgramData, moved into the machine quarantine), "cleanup-custom-task" (one custom cleanup task, sent whole), "cleanup-hibernation" (a bool: switch hibernation on or off), "cleanup-restore-registry" (parsed registry records to put back), "cleanup-restore-drivers" (a backup folder name to install driver packages from again), or "control" to stop or hold one of those.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>
    /// Sent for the sender's own bookkeeping only. The worker never reads it to decide exclusivity (a message
    /// naming its own serialisation could run an elevated install and cleanup together); see
    /// <see cref="ElevatedWorker.IsExclusiveJob"/>.
    /// </summary>
    public bool Exclusive { get; set; } = true;

    /// <summary>The job belongs to a run the app started by itself: its child processes start below normal
    /// priority in efficiency mode. Only lowers priority; the worker never grants anything because of it.</summary>
    public bool Background { get; set; }

    public JsonElement Payload { get; set; }
}

/// <summary>One reply, tagged with the job it belongs to.</summary>
public sealed class ElevatedReply
{
    public string Id { get; set; } = string.Empty;

    public JsonElement Payload { get; set; }
}

/// <summary>
/// The ELEVATED half of the app (started with --elevated-worker). It connects back to the unelevated main
/// app and serves jobs on that one pipe until the app closes it: install and uninstall batches, cleanup
/// measurements, cleanup runs.
/// One long-lived worker means a single UAC prompt per session. The cost is an administrator process living
/// as long as the app, so the pipe is authenticated in both directions, every job is validated against what
/// this app knows how to do, and the worker writes no files of its own (its log lines go back over the
/// pipe). Jobs are answered concurrently and every reply carries its job's id; only jobs that change the
/// machine take the exclusive slot.
/// </summary>
public static partial class ElevatedWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// ONE lock for every write on this pipe. Two jobs run at once and progress callbacks fire from both,
    /// so a lock per handler would let their lines interleave into unparseable text.
    /// </summary>
    private static readonly object WriteLock = new();

    /// <summary>
    /// Whether <paramref name="job"/> changes the machine and so needs the exclusion above. Derived purely
    /// from the job's kind and, for a cleanup job, whether its payload's "command" is "scan" or "analyze"
    /// (read-only); the wire's <see cref="ElevatedJob.Exclusive"/> is deliberately never read. Internal and
    /// pure so a fabricated job whose wire field lies is testable.
    /// </summary>
    internal static bool IsExclusiveJob(ElevatedJob job) => job.Kind switch
    {
        "install" or "uninstall-program" or "uninstall-restore" => true,
        "cleanup" or "cleanup-repair" or "cleanup-diskcleanup" or "cleanup-defrag" or "cleanup-registry"
            or CleanupWorker.LeftoverQuarantineKind => !IsReadOnlyCleanupCommand(job.Payload),
        // One powercfg call with fixed arguments; it touches neither an install nor a file cleanup, so it needs no exclusion.
        HibernationWorker.JobKind => false,
        // Puts back registry keys or driver packages from a backup: changes the machine, one at a time on the registry cleanup lane.
        CleanupRestoreWorker.RegistryJobKind or CleanupRestoreWorker.DriversJobKind => true,
        // Registry switches, service and task changes: one at a time on their own lane, beside installs and cleanups.
        StartupWorker.ChangeKind => true,
        // One edit, rename or recycle in the common startup folder: on the same lane, one at a time.
        StartupFolderWorker.JobKind => true,
        // A read of the startup measurement files: nothing is changed, so it runs beside everything else.
        StartupImpactWorker.JobKind => false,
        _ => true,
    };

    /// <summary>"scan" (measuring what could be freed) and "analyze" (DISM's read-only AnalyzeComponentStore)
    /// never delete anything, so they run alongside other work instead of taking the exclusive lane. Every
    /// other command arrives on the "cleanup" kind only as "clean" (see CleanupViewModel.RunElevatedAsync) or
    /// "leftovers" (removing a removed program's traces), which change the machine and stay exclusive.</summary>
    private static bool IsReadOnlyCleanupCommand(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object
        && payload.TryGetProperty("command", out var commandValue)
        && commandValue.ValueKind == JsonValueKind.String
        && commandValue.GetString() is "scan" or "analyze";

    /// <summary>
    /// Every job kind this worker accepts; anything else ends the session rather than being guessed at.
    /// The "cleanup-*" variants exist only so each gets its own lane above, keeping cleanup's five lanes from
    /// serialising against each other; all are handled by <see cref="RunCleanupAsync"/> like plain "cleanup".
    /// Extracted so an unrecognised kind can be tested without a live pipe.
    /// </summary>
    internal static bool IsRecognizedKind(string kind) =>
        kind is "install" or "uninstall-program" or "uninstall-restore" or "cleanup" or "cleanup-repair" or "cleanup-diskcleanup"
            or "cleanup-defrag" or "cleanup-registry" or CleanupWorker.LeftoverQuarantineKind or CustomTaskWorker.JobKind or HibernationWorker.JobKind
            or CleanupRestoreWorker.RegistryJobKind or CleanupRestoreWorker.DriversJobKind or "control"
        || BackgroundService.ServiceWorker.IsServiceKind(kind)
        || StartupWorker.IsStartupKind(kind)
        || kind == StartupImpactWorker.JobKind;

    private static readonly ConcurrentDictionary<string, JobControl> Active = new();

    public static async Task<int> RunAsync(string pipeName, int expectedServerProcessId, LoggingService logging, int connectTimeoutMs = 30_000)
    {
        // Anonymous impersonation: with the default the pipe SERVER may impersonate its client, and this
        // client holds an administrator token.
        // Asynchronous is required: the read loop waits for the next job while a running job writes its replies,
        // and on a pipe handle opened without overlapped I/O the write blocks behind the pending read.
        await using var pipe = new NamedPipeClientStream(
            ".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Anonymous);

        try
        {
            await pipe.ConnectAsync(connectTimeoutMs);
        }
        catch (TimeoutException)
        {
            logging.Error("Elevated worker could not connect back to the app; aborting so nothing runs unobserved.");
            logging.Flush();
            return 3;
        }

        // The other half of the handshake. When the app gives up on the pipe the name becomes free again
        // while this elevated process is still connecting, and any process running as this user could then
        // serve it, but it cannot own the process id of the app that started us.
        if (!PipePeer.IsExpectedServer(pipe, expectedServerProcessId))
        {
            logging.Error("The process serving the pipe is not the app that started this worker; aborting.");
            logging.Flush();
            return 5;
        }

        // A runtime load variable that is set here was already acted on before this code ran, and the
        // process cannot tell what got loaded. Same outcome as an unauthenticated peer: no job is run.
        var loadVariables = NativeLoadEnvironment.FindSet();
        if (loadVariables.Count > 0)
        {
            logging.Error(
                $"The environment of this elevated worker sets runtime load variables ({string.Join(", ", loadVariables)}); "
                + "the runtime reads them before any code of the worker runs, so a profiler or hook they name may already be "
                + "loaded in this process. The elevation is refused (exit code 6) and no job is run.");
            logging.Flush();
            return 6;
        }

        var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        try
        {
            return await ServeAsync(reader, writer, logging);
        }
        finally
        {
            // A pending repeat count would otherwise never reach PendingLog: this is the last line of the worker's
            // life and nothing after it logs again. Sink mode has no disk write, so this never blocks.
            logging.Flush();

            // The session ends BECAUSE the app closed the pipe, so the last flush has nowhere to go.
            // Disposing these normally would throw out of the process on the way to a clean exit.
            Close(reader);
            Close(writer);
        }
    }

    private static void Close(IDisposable stream)
    {
        try
        {
            stream.Dispose();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // the pipe is already gone; there is nothing left to flush it to
        }
    }

    private static async Task<int> ServeAsync(StreamReader reader, StreamWriter writer, LoggingService logging)
    {
        var running = new ConcurrentDictionary<Task, byte>();
        var lineReader = new BoundedLineReader(reader);
        var exitCode = 0;

        while (true)
        {
            ElevatedJob? job;
            try
            {
                var line = await lineReader.ReadLineAsync();
                if (line is null)
                    break;      // the app closed the pipe, or sent more than a job can legitimately be

                job = JsonSerializer.Deserialize<ElevatedJob>(line, JsonOptions);
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // A broken pipe is the same situation as end-of-stream, so it leaves through the one path
                // below that stops what is still running instead of returning past it.
                exitCode = 2;
                break;
            }

            // Anything unrecognised ends the session rather than being guessed at: an elevated process
            // should do nothing at all before it does the wrong thing.
            // IsNullOrEmpty: a line with "id": null deserialises to a null Id.
            if (job is null || !IsRecognizedKind(job.Kind) || string.IsNullOrEmpty(job.Id))
            {
                logging.Warn($"Elevated worker received an unusable job ('{job?.Kind}'); ending the session.");
                break;
            }

            // Stopping and holding are answered on the read loop itself, never queued behind the job they are
            // aimed at: waiting for the exclusive slot to stop the thing that holds it is a deadlock.
            if (job.Kind == "control")
            {
                Control(job, logging);
                continue;
            }

            // A worker the background service started runs only what the account's config allows.
            if (RefuseOutsideServiceScope(job, writer, logging))
                continue;

            // Logged from the derived answer, not the wire field, which is never read for the decision.
            logging.Info($"Elevated job '{job.Kind}' accepted (exclusive: {IsExclusiveJob(job)}).");

            // Registered here rather than inside the task: the pipe is ordered, so a control line that
            // follows this job always finds its switch, however soon it arrives.
            // A second job under an id still in flight would leave the first one without its stop switch; the
            // app never sends one, so it is treated like any other unusable line.
            var control = new JobControl();
            if (!Active.TryAdd(job.Id, control))
            {
                logging.Warn($"Elevated worker received a second job under a running id ('{job.Kind}'); ending the session.");
                control.Cancellation.Dispose();
                control.StopWhenIdle.Dispose();
                break;
            }

            // Each job on its own task, so the read loop is free to accept the next one immediately.
            var task = Task.Run(() => RunJobAsync(job, writer, logging, control));
            running[task] = 0;
            _ = task.ContinueWith(t => running.TryRemove(t, out _), TaskScheduler.Default);
        }

        // The pipe is gone, so nothing is watching this process. Every job in flight is stopped first, then
        // what is left is waited out.
        CancelAll(logging);

        // Never leave an elevated job half-done because the app went away mid-write: a stopped job still
        // unwinds at its own safe boundary (a DISM/sfc step runs to its end, a write is never cut), so let
        // what is running finish, bounded, then exit.
        try
        {
            await Task.WhenAll(running.Keys).WaitAsync(TimeSpan.FromMinutes(45));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
        {
            logging.Warn("Elevated worker stopped waiting for its last job.");
        }

        return exitCode;
    }

    /// <summary>
    /// Trips the stop switch of every job still in flight. This is the SAME token a Stop from the app would
    /// cancel, which is what makes it safe: each handler ends where it is allowed to, rather than being torn
    /// off mid-step. A switch may already have been disposed by its own job's finally, that race only
    /// happens when the job is ending anyway.
    /// </summary>
    internal static void CancelAll(LoggingService logging)
    {
        if (Active.IsEmpty)
            return;

        logging.Info("The app stopped listening; stopping every elevated job still in flight.");

        foreach (var control in Active.Values)
        {
            try
            {
                control.Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // its own job finished and took the switch down first
            }
        }
    }

    /// <summary>
    /// Stops or holds a running job. Unknown ids are ignored: the job may already have finished on its own,
    /// and that is a race, not an error.
    /// </summary>
    private static void Control(ElevatedJob job, LoggingService logging)
    {
        string? targetId = null;
        string? action = null;
        string? itemSourceId = null;
        string? itemId = null;
        try
        {
            if (job.Payload.TryGetProperty("jobId", out var idValue))
                targetId = idValue.GetString();

            if (job.Payload.TryGetProperty("action", out var actionValue))
                action = actionValue.GetString();

            if (job.Payload.TryGetProperty("itemSourceId", out var itemSourceValue))
                itemSourceId = itemSourceValue.GetString();

            if (job.Payload.TryGetProperty("itemId", out var itemIdValue))
                itemId = itemIdValue.GetString();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return;
        }

        if (targetId is null || !Active.TryGetValue(targetId, out var control))
            return;

        try
        {
            switch (action)
            {
                case "cancel":
                    logging.Info("Elevated job stopped on the app's request.");
                    control.Cancellation.Cancel();
                    break;

                case "stop-idle":
                    logging.Info("Elevated job asked to end if it is waiting for input.");
                    control.StopWhenIdle.Cancel();
                    break;

                case "pause":
                    control.Pause.Pause();
                    break;

                case "resume":
                    control.Pause.Resume();
                    break;

                case "cancel-item":
                    // A key this job never registered (already finished, or never existed) is ignored, not an error.
                    if (itemSourceId is not null && itemId is not null
                        && control.ItemCancellations.TryGetValue($"{itemSourceId}:{itemId}", out var itemCts))
                    {
                        logging.Info($"Elevated item '{itemSourceId}/{itemId}' stopped on the app's request.");
                        itemCts.Cancel();
                    }
                    else if (itemSourceId is not null && itemId is not null)
                    {
                        // Not running YET (the job waits behind a cleanup, or the item is queued for the serial
                        // retry) while its row already shows Running with a stop button: the stop is remembered
                        // as an already-cancelled entry, which the item picks up when it starts.
                        // GetOrAdd: the item may have registered its own source between the look-up above and
                        // here; then that one is the one to stop.
                        // A job that finished meanwhile has released its sources for good: the line is dropped.
                        switch (control.RememberStop($"{itemSourceId}:{itemId}"))
                        {
                            case ItemStop.Remembered:
                                logging.Info($"Elevated item '{itemSourceId}/{itemId}' stopped before it started.");
                                break;
                            case ItemStop.StoppedRunning:
                                logging.Info($"Elevated item '{itemSourceId}/{itemId}' stopped on the app's request.");
                                break;
                        }
                    }

                    break;
            }
        }
        catch (ObjectDisposedException)
        {
            // Same race CancelAll guards against: the job finished and disposed the switch between the
            // TryGetValue above and this call. Letting this escape would take the whole worker down.
        }
    }

    private static async Task RunJobAsync(
        ElevatedJob job, StreamWriter writer, LoggingService logging, JobControl control)
    {
        // Derived, never read off the wire: see IsExclusiveJob's own doc comment.
        var isExclusive = IsExclusiveJob(job);
        var lane = isExclusive ? LaneFor(job.Kind) : null;
        var held = false;
        IAsyncDisposable? slots = null;
        JobLog.Value = new ConcurrentQueue<string>();

        // The scope only flows with this job's async work (the handlers await, so the thread-mode background
        // scope, which must end on its own thread, cannot wrap them). It reaches every child the job starts.
        using var backgroundScope = job.Background ? BackgroundScope.Enter() : null;

        try
        {
            if (isExclusive)
            {
                // Slots first, per-kind lane second, always in that order, so two job kinds can never wait on each
                // other in opposite directions. The waiting line goes to the app BEFORE the wait: a row sitting at 0%
                // with no explanation looks hung.
                slots = await AcquireJobSlotsAsync(job, () => NotifyWaitingForCleanup(job, writer), control.Cancellation.Token);

                // With the token: a job still queued behind another one of its own kind must be stoppable
                // without first waiting for the thing in front of it to finish.
                await lane!.WaitAsync(control.Cancellation.Token);
                held = true;
            }

            // A stop that landed in the instant the slot was granted must still end the job here: from this
            // point a repair runs to its end and is never interrupted, so it must not be begun after a stop.
            // Installs are left alone: they report a stopped item by item themselves.
            if (job.Kind != "install")
                control.Cancellation.Token.ThrowIfCancellationRequested();

            if (job.Kind == "install")
                await RunInstallAsync(job, writer, logging, control);
            else if (job.Kind == "uninstall-program")
                await ProgramUninstallWorker.RunJobAsync(
                    job.Payload, writer, job.Id, logging, control.Cancellation.Token, stopWhenIdle: control.StopWhenIdle.Token);
            else if (job.Kind == "uninstall-restore")
                await QuarantineRestoreWorker.RunJobAsync(job.Payload, writer, job.Id, logging, control.Cancellation.Token);
            else if (job.Kind == CustomTaskWorker.JobKind)
                await CustomTaskWorker.RunJobAsync(job.Payload, writer, job.Id, logging, control.Cancellation.Token, control.Pause);
            else if (job.Kind == HibernationWorker.JobKind)
                await HibernationWorker.RunJobAsync(job.Payload, writer, job.Id, logging, control.Cancellation.Token);
            else if (job.Kind is CleanupRestoreWorker.RegistryJobKind or CleanupRestoreWorker.DriversJobKind)
                await CleanupRestoreWorker.RunJobAsync(job.Kind, job.Payload, writer, job.Id, logging, control.Cancellation.Token);
            else if (BackgroundService.ServiceWorker.IsServiceKind(job.Kind))
                await BackgroundService.ServiceWorker.RunJobAsync(job.Kind, job.Payload, writer, job.Id, logging);
            else if (job.Kind == StartupWorker.ChangeKind)
                await StartupWorker.RunChangeJobAsync(job.Payload, writer, job.Id, logging, control.Cancellation.Token);
            else if (job.Kind == StartupFolderWorker.JobKind)
                await StartupFolderWorker.RunJobAsync(job.Payload, writer, job.Id, logging, control.Cancellation.Token);
            else if (job.Kind == StartupImpactWorker.JobKind)
                await StartupImpactWorker.RunJobAsync(job.Payload, writer, job.Id, logging, control.Cancellation.Token);
            else
                await RunCleanupAsync(job, writer, logging, control);
        }
        catch (OperationCanceledException)
        {
            logging.Info($"Elevated job '{job.Kind}' was stopped.");
            SendJobLog(job, writer);
            Send(writer, job.Id, new InstallProgressMessage { Type = "done" });
        }
        catch (Exception ex)
        {
            // The app is waiting for this job's "done" and would otherwise wait for ever.
            logging.Error($"Elevated job '{job.Kind}' failed", ex);
            SendJobLog(job, writer);
            Send(writer, job.Id, new InstallProgressMessage { Type = "done" });
        }
        finally
        {
            // Only this job's own control: a later job with the same id keeps its stop switch.
            Active.TryRemove(new KeyValuePair<string, JobControl>(job.Id, control));

            // Resumed first: a paused job that is being torn down must not leave a worker thread parked on
            // the gate for the rest of the session.
            control.Pause.Resume();
            control.Cancellation.Dispose();
            control.StopWhenIdle.Dispose();

            // What a stop registered for an item that never started (and nothing else removed) is released
            // with the job.
            control.ReleaseItems();

            if (held && lane is not null)
                lane.Release();

            if (slots is not null)
                await slots.DisposeAsync();
        }
    }

    /// <summary>
    /// Tells the app that this install job is about to wait for a contending cleanup lane, one progress
    /// line per item so every row in the batch says why it sits at 0%. Best-effort: a payload that will
    /// not deserialize means no message goes out.
    /// </summary>
    private static void NotifyWaitingForCleanup(ElevatedJob job, StreamWriter writer)
    {
        InstallJob? file;
        try
        {
            file = job.Payload.Deserialize<InstallJob>(JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            file = null;
        }

        if (file?.Items is null)
            return;

        var text = LocalizationService.Instance["InstallWaitingForCleanup"];
        foreach (var item in file.Items)
        {
            Send(writer, job.Id, new InstallProgressMessage
            {
                Type = "progress",
                SourceId = item.SourceId,
                ItemId = item.ItemId,
                Percent = 0,
                Status = text,
            });
        }
    }

    private static async Task RunInstallAsync(
        ElevatedJob job, StreamWriter writer, LoggingService logging, JobControl control)
    {
        InstallJob? file;
        try
        {
            file = job.Payload.Deserialize<InstallJob>(JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            file = null;
        }

        IReadOnlyList<IUpdateSource>? sources;
        (file, sources) = await LimitToOwnListingAsync(file, logging, control.Cancellation.Token);

        await InstallWorker.RunJobAsync(
            file, writer, job.Id, logging, control.Cancellation.Token, sources, control.ItemCancellations, control.Pause);
    }

    internal static async Task RunCleanupAsync(
        ElevatedJob job, StreamWriter writer, LoggingService logging, JobControl control)
    {
        CleanupCommand? command;
        try
        {
            command = job.Payload.Deserialize<CleanupCommand>(JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            command = null;
        }

        // The kind chose the lane and the exclusivity before this point: a command that does not belong to it is refused.
        if (command is not null && !CleanupWorker.CommandMatchesKind(job.Kind, command.Command))
        {
            logging.Warn($"Elevated job '{job.Kind}' refused: its command '{command.Command}' does not belong to that kind.");
            command = null;
        }

        await CleanupWorker.RunCommandAsync(
            command, writer, job.Id, logging, control.Cancellation.Token, control.Pause);
    }
}
