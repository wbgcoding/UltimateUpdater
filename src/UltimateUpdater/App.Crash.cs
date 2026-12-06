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

// Crash handling: the last-resort note, the unhandled-exception hooks and the fatal-error report.
public partial class App : Application
{
    /// <summary>Best effort by definition: it runs when everything else has already failed.</summary>
    private static void WriteLastResortCrashNote(Exception? exception)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "UltimateUpdater-crash.log");

            // Same redaction as the ordinary log; the file restarts above 256 KB so it cannot grow unbounded.
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024)
                File.Delete(path);

            var line = LoggingService.Redact($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {exception}{Environment.NewLine}");
            File.AppendAllText(path, line, new UTF8Encoding(false));
        }
        catch
        {
            // nothing left to try
        }
    }

    private void InstallCrashHandlers(LoggingService logging)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            logging.Error("Unhandled UI exception", args.Exception);

            // ReportFatal shows a modal dialog and can sit there for a while; the line above must not be
            // waiting behind that, in memory only, for however long the user takes to close it.
            logging.Flush();

            ReportFatal(args.Exception, logging);
            args.Handled = true;
            _isExiting = true; // the main window must not ask "quit anyway?" behind the fatal-error box
            Shutdown(1);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            logging.Error("Unhandled exception", args.ExceptionObject as Exception);

            // This event has no Shutdown()/OnExit after it, the CLR ends the process the moment every
            // handler here returns, so this line is the only chance it gets to reach disk.
            logging.Flush();

            // Nor does OnExit run to remove the tray icon, which otherwise lingers until hovered over.
            try
            {
                _tray?.Dispose();
            }
            catch
            {
                // the process is ending regardless
            }
        };

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            // background work failing must be recorded, but it must not take the app down
            logging.Error("Unobserved background exception", args.Exception);
            args.SetObserved();
        };
    }

    /// <summary>Set while a fatal error is being reported, so one failure cannot become a stack of dialogs.</summary>
    private static bool _reportingFatal;

    /// <summary>Generic message to the user, detail to the log (SECURITY.md).</summary>
    private void ReportFatal(Exception exception, LoggingService logging)
    {
        // the elevated worker has no desktop of its own to show anything on
        if (_isWorker)
            return;

        // A modal dialog runs a nested message pump, so the app's own timers keep ticking behind it. If the
        // same fault recurs on one of those ticks the handler fires again and stacks another modal: an
        // unclosable pile of error windows instead of an exit.
        if (_reportingFatal)
            return;

        _reportingFatal = true;

        try
        {
            var logFolder = AppPaths.LogsDirectory;
            var message = string.Format(LocalizationService.Instance["FatalError"], logFolder);

            // A small dump beside the logs, written before the dialog: the dialog waits for the user. The render
            // harness never writes one.
            if (!Dialogs.SuppressInteractiveDialogs && CrashDumpWriter.TryWrite(logFolder) is { } dump)
                logging.Warn($"Crash dump written to '{dump}'.");

            // The full exception goes into the copyable Details panel, never into a shipped log, but the
            // user in front of the crash can read and copy it (SECURITY.md keeps it local, on request).
            Dialogs.ErrorWithAction(
                LocalizationService.Instance["FatalErrorHeadline"],
                message,
                exception.ToString(),
                LocalizationService.Instance["FatalErrorOpenLogFolder"],
                () => UriLauncher.OpenFolderDetached(logFolder, "log folder", logging));
        }
        catch (Exception ex)
        {
            // Last resort: this is already the crash-reporting path, so a failure here has nowhere else to
            // go but the log; throwing again would compound the original crash with a second one.
            logging.Error("Could not display the error dialog", ex);
        }
    }
}
