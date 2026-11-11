using System.IO;
using System.IO.Pipes;
using System.Text;
using UltimateUpdater.Services;

namespace UltimateUpdater.Tests;

/// <summary>The reader loop's cleanup must always release every waiting caller: no conversation
/// waits longer than its session.</summary>
public class ElevatedHostPumpTests
{
    [Fact]
    public async Task A_throwing_state_listener_does_not_stop_pending_conversations_from_completing()
    {
        var host = new ElevatedHost(new LoggingService());
        using var workerToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var appToWorker = new MemoryStream();
        using var workerEnd = new AnonymousPipeClientStream(PipeDirection.Out, workerToApp.ClientSafePipeHandle);

        host.AttachSessionForTest(
            new StreamReader(workerToApp, Encoding.UTF8),
            new StreamWriter(appToWorker, new UTF8Encoding(false)) { AutoFlush = true });

        // Armed only after the attach, so the session is up and the next flip is the pump's own cleanup.
        host.StateChanged += () => throw new InvalidOperationException("a listener bug");

        var run = host.RunAsync("install", new { }, _ => true, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(run.IsCompleted, "the job is still waiting for its reply");

        // The worker goes away: the pump reads end-of-stream and runs its cleanup.
        workerEnd.Dispose();

        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(run, finished);
        Assert.False(await run);
        Assert.False(host.IsRunning);
    }

    /// <summary>A listener that submits a job the moment the helper is announced as running must be tied
    /// to the NEW session, not to the previous one's already finished end signal (which answered "failed"
    /// at once while the new worker was healthy).</summary>
    [Fact]
    public async Task A_job_submitted_from_the_running_notification_belongs_to_the_new_session()
    {
        var host = new ElevatedHost(new LoggingService());
        using var firstToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var firstEnd = new AnonymousPipeClientStream(PipeDirection.Out, firstToApp.ClientSafePipeHandle);
        host.AttachSessionForTest(
            new StreamReader(firstToApp, Encoding.UTF8),
            new StreamWriter(new MemoryStream(), new UTF8Encoding(false)) { AutoFlush = true });

        firstEnd.Dispose();
        for (var i = 0; i < 100 && host.IsRunning; i++)
            await Task.Delay(50);
        Assert.False(host.IsRunning, "the first session should have ended");

        using var secondToApp = new AnonymousPipeServerStream(PipeDirection.In);
        using var secondEnd = new AnonymousPipeClientStream(PipeDirection.Out, secondToApp.ClientSafePipeHandle);
        Task<bool>? run = null;
        host.StateChanged += () =>
        {
            if (host.IsRunning)
                run = host.RunAsync("scan", new { }, _ => true, CancellationToken.None, allowStart: false);
        };

        host.AttachSessionForTest(
            new StreamReader(secondToApp, Encoding.UTF8),
            new StreamWriter(new MemoryStream(), new UTF8Encoding(false)) { AutoFlush = true });

        Assert.NotNull(run);
        await Task.Delay(300);
        Assert.False(run.IsCompleted, "the job was answered against the previous session's end signal");

        secondEnd.Dispose();
        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(run, finished);
        Assert.False(await run);
    }

    /// <summary>A job that must never raise a prompt checks the helper is up and then goes straight on;
    /// asking the start sequence in between would launch the helper if it ended in that instant.</summary>
    [Fact]
    public async Task A_job_that_may_not_start_the_helper_never_enters_the_start_sequence()
    {
        var host = new ElevatedHost(new LoggingService());
        var starts = 0;
        host.EnsureStartedOverrideForTest = _ =>
        {
            Interlocked.Increment(ref starts);
            return Task.FromResult(true);
        };
        host.SetRunningForTest(true);

        var reached = await host.RunAsync("scan", new { }, _ => true, CancellationToken.None, allowStart: false);

        Assert.False(reached, "there is no session behind the flag");
        Assert.Equal(0, starts);
    }

    [Fact]
    public void A_throwing_state_listener_is_logged_and_never_escapes_the_state_change()
    {
        var host = new ElevatedHost(new LoggingService());
        host.StateChanged += () => throw new InvalidOperationException("a listener bug");

        host.SetRunningForTest(true);

        Assert.True(host.IsRunning);
    }
}
