namespace UltimateUpdater.Tests;

/// <summary>The prompt never runs the real executor in any test: it is always replaced by a probe.</summary>
public class PowerActionPromptTests : IDisposable
{
    private readonly bool _suppressBefore = Dialogs.SuppressInteractiveDialogs;
    private readonly Func<PowerAction, Task<bool>> _executorBefore = PowerActionPrompt.Executor;
    private readonly Func<PowerActionCountdownViewModel, System.Windows.Window?, Task<bool>> _hostBefore = PowerActionPrompt.WindowHost;
    private readonly Action<string>? _logBefore = PowerActionPrompt.Log;
    private readonly List<PowerAction> _executed = [];

    public PowerActionPromptTests()
    {
        PowerActionPrompt.Executor = action =>
        {
            _executed.Add(action);
            return Task.FromResult(true);
        };
    }

    public void Dispose()
    {
        Dialogs.SuppressInteractiveDialogs = _suppressBefore;
        PowerActionPrompt.Executor = _executorBefore;
        PowerActionPrompt.WindowHost = _hostBefore;
        PowerActionPrompt.Log = _logBefore;
        PowerActionPrompt.PromptOverride = null;
    }

    [Fact]
    public async Task Headless_run_never_executes()
    {
        Dialogs.SuppressInteractiveDialogs = true;
        var lines = new List<string>();
        PowerActionPrompt.Log = lines.Add;

        var result = await PowerActionPrompt.RunAsync(PowerAction.Restart, "Git");

        Assert.False(result);
        Assert.Empty(_executed);
        Assert.Contains("Power action skipped: no window can be shown", lines);
    }

    [Theory]
    [InlineData(PowerAction.Restart, "/r")]
    [InlineData(PowerAction.Shutdown, "/s")]
    public void Executor_uses_the_system32_path(PowerAction action, string flag)
    {
        var (file, arguments) = PowerActionPrompt.BuildCommand(action);

        Assert.Equal(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), file);
        Assert.True(Path.IsPathRooted(file));
        Assert.Equal([flag, "/t", "0"], arguments);
    }

    [Fact]
    public async Task Second_call_while_open_returns_the_same_task()
    {
        Dialogs.SuppressInteractiveDialogs = false;
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        PowerActionPrompt.WindowHost = (_, _) => answer.Task;

        var first = PowerActionPrompt.RunAsync(PowerAction.Restart, "Git");
        var second = PowerActionPrompt.RunAsync(PowerAction.Shutdown, "Other");

        Assert.Same(first, second);

        answer.SetResult(true);
        Assert.True(await first);
        Assert.Equal([PowerAction.Restart], _executed);

        // Closed again: the next call starts a fresh prompt.
        PowerActionPrompt.WindowHost = (_, _) => Task.FromResult(false);
        Assert.False(await PowerActionPrompt.RunAsync(PowerAction.Restart, "Git"));
        Assert.Equal([PowerAction.Restart], _executed);
    }

    [Fact]
    public async Task A_guard_that_says_work_is_running_stops_the_request_after_the_countdown()
    {
        Dialogs.SuppressInteractiveDialogs = false;
        PowerActionPrompt.WindowHost = (_, _) => Task.FromResult(true);

        Assert.False(await PowerActionPrompt.RunAsync(PowerAction.Shutdown, "Git", null, () => false));
        Assert.Empty(_executed);

        Assert.True(await PowerActionPrompt.RunAsync(PowerAction.Shutdown, "Git", null, () => true));
        Assert.Equal([PowerAction.Shutdown], _executed);
    }

    [Fact]
    public async Task Prompts_that_finish_at_once_never_leave_a_stale_answer_behind()
    {
        Dialogs.SuppressInteractiveDialogs = false;
        PowerActionPrompt.WindowHost = (_, _) => Task.FromResult(true);
        Assert.True(await PowerActionPrompt.RunAsync(PowerAction.Restart, "Git"));

        PowerActionPrompt.WindowHost = (_, _) => Task.FromResult(false);
        Assert.False(await PowerActionPrompt.RunAsync(PowerAction.Restart, "Git"));
    }

    [Fact]
    public async Task A_cancelled_prompt_runs_nothing()
    {
        Dialogs.SuppressInteractiveDialogs = false;
        PowerActionPrompt.WindowHost = (_, _) => Task.FromResult(false);

        Assert.False(await PowerActionPrompt.RunAsync(PowerAction.Restart, "Git"));
        Assert.Empty(_executed);
    }
}
