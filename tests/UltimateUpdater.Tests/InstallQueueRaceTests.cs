using System.IO;
using System.IO.Pipes;
using System.Text;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>
/// Two races in <see cref="InstallQueue"/>, made deterministic through the queue's own test seams: a stop
/// click reaching a row's stop source after its owner released it, and the declined-prompt branch touching
/// the shared reported set without the lock every other writer takes.
/// </summary>
public class InstallQueueRaceTests
{
    private static UpdateItem Item(string id, string sourceId) => new()
    {
        Id = id,
        SourceId = sourceId,
        Category = UpdateCategory.DeveloperTools,
        Name = id,
        InstalledVersion = "1.0",
        AvailableVersion = "2.0",
    };

    private static InstallQueue Create(ElevatedHost? elevated, params IUpdateSource[] sources) =>
        Create(elevated, out _, sources);

    private static InstallQueue Create(ElevatedHost? elevated, out HistoryService history, params IUpdateSource[] sources)
    {
        var logging = new LoggingService();
        var temp = Directory.CreateTempSubdirectory("wu-install-race-").FullName;
        var settings = new SettingsService(logging, Path.Combine(temp, "settings.json"));
        settings.Current.Install.CreateRestorePoint = false;
        history = new HistoryService(logging, Path.Combine(temp, "history.jsonl"));
        return new InstallQueue(sources, settings, history, logging, elevated);
    }

    /// <summary>The app's end of the pipe to the helper: when the job line goes out, answers it as the helper
    /// would, with the given result lines and then the end-of-batch marker.</summary>
    private sealed class AnsweringStream(Action<string> onLine) : Stream
    {
        private readonly StringBuilder _pending = new();
        private readonly object _lock = new();

        public override void Write(byte[] buffer, int offset, int count)
        {
            string[] lines;
            lock (_lock)
            {
                _pending.Append(Encoding.UTF8.GetString(buffer, offset, count));
                var text = _pending.ToString();
                var cut = text.LastIndexOf('\n');
                if (cut < 0)
                    return;

                lines = text[..cut].Split('\n', StringSplitOptions.RemoveEmptyEntries);
                _pending.Clear().Append(text[(cut + 1)..]);
            }

            foreach (var line in lines)
                onLine(line);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Waits for a release signal and ignores the stop token, so a stop that was swallowed leaves
    /// the run alive instead of ending it.</summary>
    private sealed class ReleasableSource(string id, string? blockOnlyOn = null) : IUpdateSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => id;

        public UpdateCategory Category => UpdateCategory.DeveloperTools;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public IAsyncEnumerable<UpdateItem> ScanAsync(CancellationToken cancellationToken) => AsyncEnumerable.Empty<UpdateItem>();

        public async Task InstallAsync(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
        {
            if (blockOnlyOn is not null && item.Id != blockOnlyOn)
                return;

            Started.TrySetResult();
            await Release.Task;
        }
    }

    [Fact]
    public async Task A_stop_that_finds_its_source_already_released_is_a_no_op_not_an_exception()
    {
        var source = new ReleasableSource("scoop");
        var queue = Create(null, source);
        var seen = 0;
        queue.BeforeItemCancelForTest = cts =>
        {
            Interlocked.Increment(ref seen);

            // What the owner's release looked like before the fix: the source is gone by the time Cancel runs.
            cts.Dispose();
        };

        var run = queue.RunAsync([Item("one", "scoop")], CancellationToken.None);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var failure = Record.Exception(() => queue.CancelItem("scoop", "one"));

        Assert.Null(failure);
        Assert.Equal(1, seen);

        source.Release.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task A_finished_row_leaves_nothing_behind_for_a_stop_to_find()
    {
        // "one" finishes at once and "two" holds the run alive, so a stop on "one" is looked up while the run
        // is still registered: a stop source that leaked from the finished row would be found and cancelled.
        var source = new ReleasableSource("scoop", blockOnlyOn: "two");
        var queue = Create(null, source);
        var seen = 0;
        queue.BeforeItemCancelForTest = _ => Interlocked.Increment(ref seen);

        var run = queue.RunAsync([Item("one", "scoop"), Item("two", "scoop")], CancellationToken.None);
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));

        queue.CancelItem("scoop", "one");

        Assert.Equal(0, seen);

        source.Release.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task A_declined_prompt_records_each_row_under_the_report_lock()
    {
        var elevated = new ElevatedHost(new LoggingService())
        {
            EnsureStartedOverrideForTest = _ => Task.FromResult(false),
        };
        var queue = Create(elevated);
        var heldFor = new List<string>();
        queue.DeclinedItemRecordedForTest = item =>
        {
            if (queue.HoldsReportLock)
                heldFor.Add(item.Id);
        };
        var statuses = new List<InstallItemStatus>();
        queue.StatusChanged += status =>
        {
            lock (statuses)
                statuses.Add(status);
        };

        await queue.RunAsync([Item("a", "winget"), Item("b", "winget")], CancellationToken.None);

        Assert.Equal(["a", "b"], heldFor.Order());
        lock (statuses)
            Assert.All(["a", "b"], id => Assert.Contains(statuses, s => s.ItemId == id && s.Success == false));
    }

    /// <summary>The first attempt fails with a cause worth retrying, so its failure is held back for the retry
    /// round; the prompt is then declined for the retry. The held failure is a fact and must still reach the
    /// history, and must not linger to be mistaken for a later run's.</summary>
    [Fact]
    public async Task A_declined_retry_prompt_still_writes_the_failure_the_first_attempt_had_held_back()
    {
        const string detail = "winget: install failed for 'a'. (exit code 1618)";
        var prompts = 0;
        var host = new ElevatedHost(new LoggingService())
        {
            // the queue asks once itself and the host asks again when it runs the job: the first batch answers
            // both with yes, the retry batch is declined at its first ask
            EnsureStartedOverrideForTest = _ => Task.FromResult(Interlocked.Increment(ref prompts) <= 2),
        };
        using var workerToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var workerEnd = new AnonymousPipeClientStream(PipeDirection.Out, workerToApp.ClientSafePipeHandle);
        using var replies = new StreamWriter(workerEnd, new UTF8Encoding(false)) { AutoFlush = true };
        var answering = new AnsweringStream(line =>
        {
            const string marker = "\"id\":\"";
            var from = line.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
            var id = line[from..line.IndexOf('"', from)];
            lock (replies)
            {
                replies.WriteLine(
                    $"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"result\",\"sourceId\":\"winget\",\"itemId\":\"a\"," +
                    $"\"success\":false,\"error\":\"failed\",\"detail\":\"{detail}\"}}}}");
                replies.WriteLine($"{{\"id\":\"{id}\",\"payload\":{{\"type\":\"done\"}}}}");
            }
        });
        host.AttachSessionForTest(
            new StreamReader(workerToApp, Encoding.UTF8),
            new StreamWriter(answering, new UTF8Encoding(false)) { AutoFlush = true });
        var queue = Create(host, out var history);

        await queue.RunAsync([Item("a", "winget")], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(3, prompts);
        var entry = Assert.Single(history.Read(), e => e.ItemId == "a");
        Assert.False(entry.Success);
        Assert.Equal("failed", entry.Error);
        Assert.Equal(detail, entry.Detail);
    }
}
