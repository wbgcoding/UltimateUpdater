using System.IO;
using System.Windows;

namespace UltimateUpdater.Services.App;

/// <summary>What the PC is asked to do once the countdown ends.</summary>
public enum PowerAction
{
    Restart,
    Shutdown,
}

/// <summary>
/// The one door for every restart or shutdown the app triggers: a countdown window first, the request to Windows
/// only after it ran out or "now" was clicked. Nothing else in the app starts <c>shutdown.exe</c>.
/// </summary>
public static class PowerActionPrompt
{
    /// <summary>How long the window waits before it acts on its own.</summary>
    public static TimeSpan Countdown { get; } = TimeSpan.FromMinutes(5);

    /// <summary>Test and review-harness seam: replaces the window AND the request, so nothing is ever started. Null in production.</summary>
    internal static Func<PowerAction, string, Window?, Task<bool>>? PromptOverride { get; set; }

    /// <summary>Hands the request to Windows; true on exit code 0. Replaced by tests, never run by one.</summary>
    internal static Func<PowerAction, Task<bool>> Executor { get; set; } = ExecuteAsync;

    /// <summary>Shows the countdown for the view model and answers whether it ended in "go ahead". A test replaces it with a probe.</summary>
    internal static Func<PowerActionCountdownViewModel, Window?, Task<bool>> WindowHost { get; set; } = PowerActionCountdownWindow.ShowAsync;

    /// <summary>Where the two log lines go; wired once at startup, null in tests that do not care.</summary>
    internal static Action<string>? Log { get; set; }

    /// <summary>The clock the countdown runs on; a test swaps it for a hand-driven one.</summary>
    internal static TimeProvider Time { get; set; } = TimeProvider.System;

    private static readonly object Gate = new();
    private static Task<bool>? _open;

    /// <summary>The window of the prompt in progress, so a second call can raise it.</summary>
    private static Window? _openWindow;

    /// <summary>Shows the countdown and, if it ends in "go ahead", asks Windows to restart or shut down. True only when Windows accepted the request; false on cancel, close, a headless run or a refusal. A call while a prompt is open raises that window and returns the same task.</summary>
    /// <param name="stillAllowed">Asked once more right before Windows is told to act, after the countdown ran out or "now" was clicked; false skips the request (work started meanwhile). Null = always allowed.</param>
    public static Task<bool> RunAsync(PowerAction action, string reason, Window? owner = null, Func<bool>? stillAllowed = null)
    {
        if (PromptOverride is { } over)
            return over(action, reason, owner);

        if (Dialogs.SuppressInteractiveDialogs)
        {
            Log?.Invoke("Power action skipped: no window can be shown");
            return Task.FromResult(false);
        }

        lock (Gate)
        {
            if (_open is not null)
            {
                var window = _openWindow;
                window?.Dispatcher.BeginInvoke(() => window.Activate());
                return _open;
            }

            var task = RunCoreAsync(action, reason, owner, stillAllowed);
            _open = task;

            // Cleared here, after the assignment, so a prompt that finished synchronously cannot leave itself behind as the open one.
            _ = task.ContinueWith(
                finished =>
                {
                    lock (Gate)
                    {
                        if (ReferenceEquals(_open, finished))
                        {
                            _open = null;
                            _openWindow = null;
                        }
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            return task;
        }
    }

    /// <summary>Called by the window once it exists, so a second request can raise it.</summary>
    internal static void NoteOpenWindow(Window? window)
    {
        lock (Gate)
            _openWindow = window;
    }

    private static async Task<bool> RunCoreAsync(PowerAction action, string reason, Window? owner, Func<bool>? stillAllowed)
    {
        var viewModel = new PowerActionCountdownViewModel(action, reason, Time);
        var go = await WindowHost(viewModel, owner);
        if (!go)
            return false;

        // The countdown ran for minutes: work the user started meanwhile must not be cut off by the request.
        if (stillAllowed is not null && !stillAllowed())
        {
            Log?.Invoke($"Power action {Name(action)} skipped: work is running again");
            return false;
        }

        Log?.Invoke($"Power action {Name(action)} requested: {reason}");
        var accepted = await Executor(action);
        if (!accepted)
            Dialogs.Error(LocalizationService.Instance["PowerActionFailed"]);

        return accepted;
    }

    /// <summary>The program and arguments of the request: the system directory's own <c>shutdown.exe</c>, never a name looked up on the search path.</summary>
    internal static (string FileName, string[] Arguments) BuildCommand(PowerAction action) =>
        (Path.Combine(Environment.SystemDirectory, "shutdown.exe"), [action == PowerAction.Restart ? "/r" : "/s", "/t", "0"]);

    private static async Task<bool> ExecuteAsync(PowerAction action)
    {
        var name = Name(action);
        var (file, arguments) = BuildCommand(action);

        try
        {
            var result = await ProcessRunner.RunAsync(file, arguments, TimeSpan.FromSeconds(10), CancellationToken.None);
            Log?.Invoke($"Power action {name} finished with exit code {result.ExitCode}");
            return result.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"Power action {name} could not be started: {ex.Message}");
            return false;
        }
    }

    private static string Name(PowerAction action) => action == PowerAction.Restart ? "restart" : "shutdown";
}
