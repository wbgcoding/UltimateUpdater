using System.Diagnostics;
using System.IO;
using System.Text;

namespace UltimateUpdater.Services.Processes;

public static partial class ProcessRunner
{
    /// <summary>Guards against a runaway tool filling memory; output beyond this is discarded.</summary>
    private const int MaxOutputChars = 10 * 1024 * 1024;

    /// <summary>How long the pumps get to drain after the process has exited, before the wait for EOF is
    /// given up and the token cancelled.</summary>
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the pumps get after that cancel before this stops waiting on them. Cancelling
    /// <paramref name="timeoutCts"/> does not reliably unblock an in-flight read: a grandchild (an MSI custom
    /// action, a vendor updater, node behind npm.cmd) can inherit the pipe's write handle and hold it open
    /// after the started process is gone, and the pipe read beneath
    /// <see cref="TextReader.ReadAsync(Memory{char}, CancellationToken)"/> does not abort on cancel.
    /// </summary>
    private static readonly TimeSpan CancelDrainTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Receives the one line written when the pumps outlive a kill; wired to the application log at
    /// startup. Null (tests, tools) means the line is dropped.</summary>
    internal static Action<string>? Diagnostics { get; set; }

    /// <summary>
    /// Ends the output pumps after the child was killed. A descendant that escaped the kill (a breakaway
    /// child, a detached grandchild) still holds the inherited write end, so EOF never arrives and an
    /// unbounded wait would hang a stop or a timeout. The pumps get <paramref name="bound"/> to end on their
    /// own; if they do not, the readers are disposed (which ends the reads with an exception the pump
    /// absorbs) and they get the same bound again. The sinks are only read after this returns.
    /// </summary>
    internal static async Task StopPumpsAsync(Task pumps, IChildProcess child, TimeSpan bound, string tool)
    {
        try
        {
            await pumps.WaitAsync(bound, CancellationToken.None);
            return;
        }
        catch (TimeoutException)
        {
            // fall through to the reader disposal below
        }
        catch
        {
            // a faulted pump is as ended as a finished one
            return;
        }

        Diagnostics?.Invoke($"Output of '{Path.GetFileName(tool)}' did not end after the stop; closing its readers.");

        DisposeQuietly(child.StandardOutput);
        DisposeQuietly(child.StandardError);
        await SwallowAsync(pumps.WaitAsync(bound, CancellationToken.None));
    }

    private static void DisposeQuietly(IDisposable reader)
    {
        try
        {
            reader.Dispose();
        }
        catch
        {
            // best effort on the cancel path
        }
    }

    /// <summary>
    /// Waits for <paramref name="pumps"/> (<c>Task.WhenAll</c> of the stdout/stderr readers) to finish once
    /// the process has exited normally, bounded twice so it can never hang: first by
    /// <paramref name="drainTimeout"/> for the ordinary "EOF has not quite arrived" case, then by
    /// <paramref name="cancelDrainTimeout"/> after cancelling <paramref name="timeoutCts"/>. Internal so a
    /// test can use a pump that never completes without waiting out the production timeouts.
    /// </summary>
    internal static async Task DrainPumpsAsync(
        Task pumps, CancellationTokenSource timeoutCts, TimeSpan drainTimeout, TimeSpan cancelDrainTimeout)
    {
        try
        {
            await pumps.WaitAsync(drainTimeout, CancellationToken.None);
        }
        catch (TimeoutException)
        {
            // The process is gone; whatever still holds a pipe is not ours. The pumps still append to the same
            // StringBuilders read afterwards, the same torn-text race as on the cancel path, so stop them here too.
            await timeoutCts.CancelAsync();
            await SwallowAsync(pumps.WaitAsync(cancelDrainTimeout, CancellationToken.None));
        }
    }

    /// <summary>
    /// Polls the shared last-activity timestamp the stdout/stderr pumps update on every byte; once it has
    /// been silent for <paramref name="idleTimeout"/>, marks it and cancels <paramref name="timeoutCts"/> so
    /// the caller's wait ends instead of running to the full hard deadline.
    /// </summary>
    private static async Task WatchForIdleAsync(
        TimeSpan idleTimeout,
        Func<long> readLastActivityTicks,
        Action markIdle,
        CancellationTokenSource timeoutCts,
        CancellationToken stopToken)
    {
        try
        {
            using var ticker = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await ticker.WaitForNextTickAsync(stopToken))
            {
                var silentFor = TimeSpan.FromMilliseconds(Environment.TickCount64 - readLastActivityTicks());
                if (silentFor < idleTimeout)
                    continue;

                markIdle();
                await timeoutCts.CancelAsync();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // the call finished, or was cancelled/timed out some other way, before this noticed anything
        }
        catch (ObjectDisposedException)
        {
            // timeoutCts was already disposed by the caller returning before this loop's next tick
        }
    }

    /// <summary>Test seam: stands in for the system look at the process tree.</summary>
    internal static readonly AsyncLocal<Func<int, TreeActivity>?> TreeSamplerForTest = new();

    /// <summary>Test seam: stands in for the look at whether the Windows Installer is busy.</summary>
    internal static readonly AsyncLocal<Func<bool>?> InstallerBusyProbeForTest = new();

    /// <summary>True while a Windows Installer transaction is running anywhere on the machine (the
    /// <c>_MSIExecute</c> mutex is held). The work of an MSI removal runs in the installer service, outside the
    /// tool's tree, so a tree that only waits for it looks idle although the removal is mid-transaction.</summary>
    internal static bool IsWindowsInstallerBusy()
    {
        if (InstallerBusyProbeForTest.Value is { } probe)
            return probe();

        try
        {
            if (!Mutex.TryOpenExisting(@"Global\_MSIExecute", out var mutex))
                return false;

            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // The mutex exists and cannot be opened: the installer is busy.
            return true;
        }
        catch (Exception ex) when (ex is IOException or WaitHandleCannotBeOpenedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Looks at the tool's whole process tree every sample interval; once <see cref="StallDetector"/> says
    /// it has shown no life for the whole window (or <paramref name="stopWhenIdle"/> was cancelled and it has shown none
    /// for <see cref="StallWatchOptions.StopIdle"/>), marks it and cancels <paramref name="timeoutCts"/> so the
    /// tree is stopped instead of running to the full install deadline.
    /// </summary>
    private static async Task WatchForStallAsync(
        StallWatchOptions options, int rootId, Action markStalled, CancellationTokenSource timeoutCts,
        CancellationToken stopToken, CancellationToken stopWhenIdle, bool watchInstallerService = false)
    {
        var detector = new StallDetector(options);
        var sampler = TreeSamplerForTest.Value ?? ProcessTreeSampler.Sample;
        try
        {
            using var ticker = new PeriodicTimer(options.SampleInterval);
            do
            {
                var activity = await Task.Run(() => sampler(rootId), CancellationToken.None);
                var now = Environment.TickCount64;
                var stalled = detector.Observe(now, activity, externalLife: watchInstallerService && IsWindowsInstallerBusy());

                // A stop by the person ends only a tree that is waiting right now: a removal that is still working
                // is left to finish (ending it halfway leaves a program neither installed nor gone).
                if (!stalled && !(stopWhenIdle.IsCancellationRequested && detector.IdleFor(now) >= options.StopIdle))
                    continue;

                markStalled();
                await timeoutCts.CancelAsync();
                return;
            }
            while (await ticker.WaitForNextTickAsync(stopToken));
        }
        catch (OperationCanceledException)
        {
            // the call ended before the window ran out
        }
        catch (ObjectDisposedException)
        {
            // timeoutCts was already disposed by the caller returning
        }
    }

    private static void NoOp(string segment)
    {
    }

    /// <summary>
    /// Reads output character by character and hands each completed segment (text terminated by '\r', '\n'
    /// or '\b') to the callback, while accumulating the whole output for the final result. A throwing
    /// callback must never fault the read loop, so it is guarded.
    /// </summary>
    /// <param name="onActivity">Raised on every raw chunk read, before it is split into segments: the
    /// idle-timeout watchdog's liveness signal.</param>
    internal static async Task PumpAsync(
        TextReader reader, StringBuilder sink, Action<string> onSegment, CancellationToken cancellationToken,
        Action? onActivity = null)
    {
        var buffer = new char[4096];
        var segment = new StringBuilder();

        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            {
                onActivity?.Invoke();

                for (var i = 0; i < read; i++)
                {
                    var c = buffer[i];

                    // '\b' as well as '\r'/'\n': DISM redraws its progress bar with backspaces and emits no newline
                    // until the step is over.
                    if (c is '\r' or '\n' or '\b')
                        Emit(segment, sink, onSegment);
                    else
                    {
                        segment.Append(c);

                        // A delimiter-free stream would grow this buffer without bound; MaxOutputChars only guards the
                        // sink after a segment completes. Force a flush once one segment alone exceeds the cap.
                        if (segment.Length >= MaxOutputChars)
                            Emit(segment, sink, onSegment);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // the process was killed; whatever was captured so far is enough
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // the pipe closed under us on shutdown; not worth faulting the whole run
        }

        Emit(segment, sink, onSegment);
    }

    private static void Emit(StringBuilder segment, StringBuilder sink, Action<string> onSegment)
    {
        if (segment.Length == 0)
            return;

        var text = segment.ToString();
        segment.Clear();

        // The bounded drain can give up on a pump that is still running (a grandchild holding the pipe
        // open), and the result is read off this same StringBuilder afterwards (ReadSink). StringBuilder is not
        // thread-safe for a concurrent read and append, so both lock on the sink itself.
        lock (sink)
            Append(sink, text);

        try
        {
            onSegment(text);
        }
        catch
        {
            // a parser fault must not stop the tool's output from being read
        }
    }

    /// <summary>The final read of a pump's sink, under the same lock <see cref="Emit"/> appends through.</summary>
    private static string ReadSink(StringBuilder sink)
    {
        lock (sink)
            return sink.ToString();
    }

    private static async Task SwallowAsync(Task task)
    {
        try
        {
            await task;
        }
        catch
        {
            // best effort on the cancel path
        }
    }

    private static void Append(StringBuilder builder, string? line)
    {
        var room = MaxOutputChars - builder.Length;
        if (line is null || room <= 0)
            return;

        // Only what still fits: checking the cap and then appending a whole segment could take the buffer to
        // nearly twice the ceiling when a tool prints one enormous line.
        builder.AppendLine(line.Length <= room ? line : line[..room]);
    }

    /// <summary>Ends the child's standard input at once: a tool that asks a question reads end-of-file instead of waiting
    /// for input nobody can give. A child that already exited has nothing left to close.</summary>
    internal static void CloseStandardInput(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // The pipe is already broken or the child is gone: the goal (no input) holds anyway.
        }
    }
}
