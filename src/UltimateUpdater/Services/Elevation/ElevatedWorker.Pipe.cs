using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Elevation;

// Pipe helpers: stop switches, the log queue, the reply writer and the bounded line reader.
public static partial class ElevatedWorker
{
    /// <summary>
    /// The stop switch and the hold of a running job, so a stop does not have to wait for every remaining
    /// package of an elevated batch.
    /// </summary>
    internal sealed class JobControl
    {
        public CancellationTokenSource Cancellation { get; } = new();

        /// <summary>Tripped by the app's "stop-idle" control: a removal whose process tree is waiting for input is
        /// ended; one that works is left alone.</summary>
        public CancellationTokenSource StopWhenIdle { get; } = new();

        public PauseGate Pause { get; } = new();

        /// <summary>
        /// Per-item cancellation sources for this job, keyed <c>"sourceId:itemId"</c>: stops one item without
        /// touching <see cref="Cancellation"/>, the whole-job switch. Populated by <see cref="InstallWorker"/>
        /// for the span of one item's install/uninstall call. A key this dictionary does not have is ignored by
        /// <see cref="Control"/>: the item may already have finished, which is a race, not an error.
        /// </summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, CancellationTokenSource> ItemCancellations { get; } = new();

        private readonly object _itemGate = new();
        private bool _finished;

        /// <summary>Remembers a stop for an item that has not registered its own source yet, as an
        /// already-cancelled entry the item picks up when it starts. GetOrAdd: the item may have registered its
        /// source between the caller's look-up and here; then that one is stopped. Nothing is added once the job
        /// has finished (the entry would never be disposed or removed).</summary>
        internal ItemStop RememberStop(string key)
        {
            lock (_itemGate)
            {
                if (_finished)
                    return ItemStop.JobFinished;

                var stopped = new CancellationTokenSource();
                stopped.Cancel();
                var registered = ItemCancellations.GetOrAdd(key, stopped);
                if (ReferenceEquals(registered, stopped))
                    return ItemStop.Remembered;

                stopped.Dispose();
                registered.Cancel();
                return ItemStop.StoppedRunning;
            }
        }

        /// <summary>Releases every item source and refuses further stops; called once when the job ends.</summary>
        internal void ReleaseItems()
        {
            lock (_itemGate)
            {
                _finished = true;
                foreach (var itemCancellation in ItemCancellations.Values)
                    itemCancellation.Dispose();

                ItemCancellations.Clear();
            }
        }
    }

    internal enum ItemStop { Remembered, StoppedRunning, JobFinished }

    /// <summary>
    /// Log lines waiting to go back to the app. This process must not write files (every directory it could
    /// write to belongs to the unelevated user), so lines are held here and drained by the job that logged
    /// them. Lines logged outside any job (the read loop) wait for whichever job drains next.
    /// </summary>
    private static readonly ConcurrentQueue<string> PendingLog = new();

    /// <summary>The running job's own queue; flows to every task and timer the job starts, so two jobs
    /// running at once never send each other's lines under their own id.</summary>
    private static readonly AsyncLocal<ConcurrentQueue<string>?> JobLog = new();

    public static void CollectLog(string line) => (JobLog.Value ?? PendingLog).Enqueue(line);

    /// <summary>Runs <paramref name="body"/> with a log queue of its own, so lines it (or anything it starts)
    /// logs are drained only by the same job.</summary>
    internal static async Task RunWithJobLogAsync(Func<Task> body)
    {
        // An async method: the value set here is visible to what body starts and never leaks to the caller.
        JobLog.Value = new ConcurrentQueue<string>();
        await body();
    }

    internal static bool TryDequeueLog(out string line)
    {
        var own = JobLog.Value;
        if (own is not null && own.TryDequeue(out line!))
            return true;

        return PendingLog.TryDequeue(out line!);
    }

    /// <summary>Hands every log line held for the running job to the app (the only side that writes files), each wrapped by
    /// <paramref name="toMessage"/> in the shape its job kind uses. Stops once the app has stopped listening.</summary>
    internal static void DrainLog(StreamWriter writer, string jobId, Func<string, object> toMessage)
    {
        while (TryDequeueLog(out var line))
        {
            if (!Send(writer, jobId, toMessage(line)))
                return;
        }
    }

    /// <summary>
    /// Writes one reply for <paramref name="jobId"/>. Returns false once the app has stopped listening.
    /// Synchronous and locked: this is called from IProgress callbacks on several threads.
    /// </summary>
    internal static bool Send(StreamWriter writer, string jobId, object message)
    {
        try
        {
            var envelope = new
            {
                id = jobId,
                payload = JsonSerializer.SerializeToElement(message, JsonOptions),
            };

            lock (WriteLock)
                writer.WriteLine(JsonSerializer.Serialize(envelope, JsonOptions));

            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// The largest a single job line may be. A batch is capped at 500 items with 512 characters per field
    /// (see <see cref="InstallWorker"/>), but those limits apply after deserialisation, and an unbounded line
    /// would let a compromised parent make this administrator process allocate without limit first.
    /// </summary>
    private const int MaxJobLineChars = 2 * 1024 * 1024;

    /// <summary>
    /// Reads job lines in blocks of 4 KB instead of one character per call. Characters read past the end
    /// of a line stay in this reader for the next call. A line that runs past <see cref="MaxJobLineChars"/>
    /// ends the session.
    /// </summary>
    internal sealed class BoundedLineReader(StreamReader reader)
    {
        private readonly char[] _buffer = new char[4096];
        private int _position;
        private int _length;

        /// <summary>One line, or null at end of stream and for a line that runs past the ceiling.</summary>
        public async Task<string?> ReadLineAsync()
        {
            var builder = new System.Text.StringBuilder();

            while (true)
            {
                if (_position >= _length)
                {
                    _length = await reader.ReadAsync(_buffer, 0, _buffer.Length);
                    _position = 0;
                    if (_length == 0)
                        return builder.Length > 0 ? builder.ToString().TrimEnd('\r') : null;
                }

                var end = Array.IndexOf(_buffer, '\n', _position, _length - _position);
                var take = (end < 0 ? _length : end) - _position;
                if (builder.Length + take > MaxJobLineChars)
                    return null;

                builder.Append(_buffer, _position, take);
                if (end >= 0)
                {
                    _position = end + 1;
                    return builder.ToString().TrimEnd('\r');
                }

                _position = _length;
            }
        }
    }

    /// <summary>Sends the job's own log lines that no worker handler drained (the job ended on a stop or an
    /// error), in the shape the job's kind uses, before its closing line.</summary>
    private static void SendJobLog(ElevatedJob job, StreamWriter writer)
    {
        while (TryDequeueLog(out var line))
        {
            object message = job.Kind is "install" or "uninstall-program" or "uninstall-restore"
                ? new InstallProgressMessage { Type = "log", Status = line }
                : new CleanupWorkerMessage { Type = "log", Text = line };
            if (!Send(writer, job.Id, message))
                return;
        }
    }
}
