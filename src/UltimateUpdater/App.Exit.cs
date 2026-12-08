using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater;

// Ending the app: session end, the installer's close request, the quit confirmations and OnExit.
public partial class App : Application
{
    /// <summary>Windows logging off or shutting down: the main window's Closing must not ask "quit anyway?"
    /// in the middle of it (the answer cannot be honoured; it only holds the shutdown until Windows kills
    /// the app).</summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // WPF's own hidden window also receives an installer's close request (it arrives as a session-end
        // query) and shuts the app down unless this cancels it. A busy app refuses that request like the
        // installer listener does; only a real logoff or shutdown is let through.
        if (ShouldRefuseSessionEnd(_mainViewModel?.WorkIsRunning == true, SessionReallyEnding()))
        {
            e.Cancel = true;
            LogRefusedCloseRequest();
            return;
        }

        _isExiting = true;
        base.OnSessionEnding(e);
    }

    internal static bool ShouldRefuseSessionEnd(bool workRunning, bool sessionReallyEnding) =>
        workRunning && !sessionReallyEnding;

    private const int SmShuttingDown = 0x2000;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>Set by Windows only while the session itself is ending; a Restart Manager close request
    /// from an installer leaves it clear.</summary>
    private static bool SessionReallyEnding() => GetSystemMetrics(SmShuttingDown) != 0;

    /// <summary>The installer asked while a scan, install or cleanup is running: the app stays up and the
    /// installer (or the person behind it) decides what to do next.</summary>
    private void LogRefusedCloseRequest() =>
        _logging?.Info("The installer asked the app to close, but work is running: refusing");

    /// <summary>Same rule as the close request above: a busy app refuses. Nothing that works with the system
    /// (an install batch, a cleanup, a drive optimisation) is ever cut off by a signal any process of this user
    /// may send, and no question is put to a person who may not be there.</summary>
    private void HandleInstallerExitRequest(MainViewModel mainViewModel)
    {
        if (_isExiting)
            return;

        if (mainViewModel.WorkIsRunning)
        {
            LogRefusedCloseRequest();
            return;
        }

        ExitWithoutPrompt();
    }

    /// <summary>The installer asked an idle app to close because it needs the files: no question is put to a
    /// person who may not be there at all. A busy app never gets here, it refuses the request.</summary>
    private void ExitWithoutPrompt()
    {
        _logging?.Info("The installer asked the app to close: exiting");
        _isExiting = true;
        Shutdown();
    }

    /// <summary>The app's own uninstaller was started and needs the files: the app ends at once instead of hiding to the tray.
    /// Only reached when nothing else was working (the uninstaller checks that first).</summary>
    internal void ExitForOwnUninstaller()
    {
        _logging?.Info("The own uninstaller was started: exiting");
        _isExiting = true;
        Shutdown();
    }

    /// <summary>Real exit, as opposed to close-to-tray.</summary>
    internal void ExitApplication()
    {
        // Quitting kills a running drive optimisation (no scheduled task carries on), unlike a plain cleanup run. Both quit paths reach here.
        if (DefragRunState.IsRunning && !ConfirmQuitDuringDriveOptimisation())
            return;

        // An install batch or a cleanup run dies with the process, leaving half-installed packages and no history.
        if (!DefragRunState.IsRunning && _mainViewModel?.WorkIsRunning == true && !ConfirmQuitDuringRunningWork())
            return;

        _isExiting = true;
        WaitForUninstallRunToEnd();
        Shutdown();
    }

    /// <summary>The longest a quit waits for a cancelled uninstall run to wind down.</summary>
    private static readonly TimeSpan UninstallEndCap = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A running uninstall is cancelled and given a moment to end, so no removal tool is left running unattended.
    /// Waits by pumping the dispatcher: the run posts its updates to the UI thread, a blocking wait would deadlock.
    /// </summary>
    private void WaitForUninstallRunToEnd()
    {
        if (_mainViewModel is not { UninstallIsBusy: true } main)
            return;

        var frame = new System.Windows.Threading.DispatcherFrame();
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _ = main.EndUninstallRunAsync(UninstallEndCap).ContinueWith(
            _ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static bool ConfirmQuitDuringRunningWork()
    {
        var loc = LocalizationService.Instance;
        return Dialogs.Confirm(
            loc["WorkQuitWarningTitle"],
            loc["WorkQuitWarningBody"],
            confirmText: loc["DefragQuitAnyway"],
            cancelText: loc["DefragKeepRunning"],
            destructive: true);
    }

    private static bool ConfirmQuitDuringDriveOptimisation()
    {
        var loc = LocalizationService.Instance;
        return Dialogs.Confirm(
            loc["DefragQuitWarningTitle"],
            loc["DefragQuitWarningBody"],
            confirmText: loc["DefragQuitAnyway"],
            cancelText: loc["DefragKeepRunning"],
            destructive: true);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Settings are written on a delay, so the last click before exit may still be pending: flush first, before anything that could fail.
        _settings?.Flush();

        // After a data folder move this run still writes to the old folder until the restart; what it
        // wrote since the copy has to follow, or the new folder would start without it.
        // The elevated worker writes no files: it must not even touch AppPaths.
        if (!_isWorker)
            AppPaths.SyncPendingDataFolder();

        _mainViewModel?.DiscardUnstartedSelfUpdate();
        _mainViewModel?.CancelUninstallPrefetch();

        _scheduler?.Dispose();
        _taskSync?.Dispose();
        _tray?.Dispose();
        _busyTimer?.Stop();
        _busySignal?.Dispose();
        _installerListener?.Dispose();
        _exitRequests?.Dispose();

        // Closing the pipe is the shutdown protocol for the elevated helper; bounded wait since this
        // runs on the UI thread with the window gone.
        _elevated?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));

        SingleInstanceService.Release();
        _logging?.Event(ActivityLog.App, "exit");

        // Anything still being counted as a repeat belongs in the file before the process is gone.
        _logging?.Flush();

        // Shutdown(code) only queues the exit, so OnExit runs after OnStartup's report above: this second
        // line is the one that covers the whole process lifetime.
        if (_isWorker && Environment.GetCommandLineArgs().Contains(ReportAppPathsTouchArgument))
            Console.WriteLine($"AppPathsTouched={AppPathsTouchTracker.WasTouched}");

        base.OnExit(e);
    }
}
