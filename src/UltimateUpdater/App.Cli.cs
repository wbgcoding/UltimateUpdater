using System.IO;
using UltimateUpdater.Services.Cli;

namespace UltimateUpdater;

// The command line run (--list, --install, --cleanup, --help): no window, no tray icon, one command, then out.
public partial class App : Application
{
    /// <summary>
    /// Runs the command line when the arguments name one, and says so. False means this is a normal start and nothing
    /// was touched. Called right after the elevated-worker branch and before the single-instance lock, so a usage
    /// error or <c>--help</c> never needs the lock, while a command that reads or changes anything refuses with exit
    /// code 3 when a window or tray copy (or another command line run) holds it. The lock is the same atomic one the
    /// window takes, so no second installer can start beside a running copy.
    /// </summary>
    private async Task<bool> TryRunCommandLineAsync(string[] args, LoggingService logging)
    {
        var parsed = CliArguments.Parse(args);
        if (!parsed.IsCli)
            return false;

        // Nothing may ask a question: a dialog nobody can see would hold the run for ever.
        Dialogs.SuppressInteractiveDialogs = true;

        using var console = CliConsole.Open();
        var exitCode = CliRunner.ExitUsage;
        try
        {
            if (parsed.Command is not { } command)
            {
                var message = parsed.Error ?? "wrong arguments";
                exitCode = new CliRunner(console, logging).Usage(message);
                logging.Info($"cli: usage error exit {exitCode}");
            }
            else if (command.Kind == CliCommandKind.Help)
            {
                exitCode = await new CliRunner(console, logging).RunAsync(command, CancellationToken.None);
            }
            else if (!SingleInstanceService.TryAcquire(logging))
            {
                var language = CliStartup.ReadSavedLanguage(Path.Combine(AppPaths.DataDirectory, "settings.json"));
                console.WriteErrorLine(CliStartup.AlreadyRunningText(language));
                exitCode = CliRunner.ExitAlreadyRunning;
                logging.Info($"cli: refused, another copy is running, exit {exitCode}");
            }
            else
            {
                try
                {
                    CliRunMarker.Hold();
                    exitCode = await new CliRunner(console, logging).RunAsync(command, CancellationToken.None);
                }
                finally
                {
                    CliRunMarker.Release();
                    SingleInstanceService.Release();
                }
            }
        }
        catch (Exception ex)
        {
            logging.Error("cli: the run failed", ex);
            exitCode = CliRunner.ExitFailed;
        }

        Environment.ExitCode = exitCode;
        Shutdown(exitCode);
        return true;
    }
}
