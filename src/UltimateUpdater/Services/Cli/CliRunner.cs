namespace UltimateUpdater.Services.Cli;

/// <summary>
/// Runs one parsed command line command and returns the exit code. Everything it needs comes in through the
/// constructor, so a test drives it with fake sources and a recording output; the app wires the real ones (see
/// <c>App.Cli.cs</c>). Output is English and stable (scripts parse it); the language of the window never reaches it.
/// </summary>
internal sealed partial class CliRunner(ICliOutput output, LoggingService logging, CliServices? services = null)
{
    /// <summary>Everything went through, or there was nothing to do.</summary>
    public const int ExitDone = 0;

    /// <summary>At least one item failed.</summary>
    public const int ExitFailed = 1;

    /// <summary>Wrong arguments or an id that names nothing.</summary>
    public const int ExitUsage = 2;

    /// <summary>The window or tray copy (or another command line run) holds the single-instance lock.</summary>
    public const int ExitAlreadyRunning = 3;

    /// <summary>
    /// Nothing failed, but an update that was named on the command line was left out: it is ignored, snoozed or held back
    /// (without <c>--force</c>), or its program is running. A script that needs that update installed must not read this as done.
    /// </summary>
    public const int ExitSkipped = 4;

    /// <summary>The usage text, line by line. Printed by <c>--help</c> and after a usage error.</summary>
    public static IReadOnlyList<string> UsageLines { get; } =
    [
        "Ultimate Updater command line",
        "",
        "  UltimateUpdater.exe --list [updates|programs|profiles] [--json]",
        "  UltimateUpdater.exe --install <source:id> [<source:id> ...] [--force]",
        "  UltimateUpdater.exe --install all [--include-major]",
        "  UltimateUpdater.exe --cleanup <profile>",
        "  UltimateUpdater.exe --help",
        "",
        "--force installs a named update that is ignored, postponed or held back.",
        "Exit codes: 0 done, 1 some items failed, 2 wrong arguments, 3 Ultimate Updater is already running,",
        "4 a named update was left out (ignored, postponed, held back or its program is running).",
        "In cmd run it with: start /wait \"\" UltimateUpdater.exe --list",
        "In PowerShell pipe it: .\\UltimateUpdater.exe --list --json | ConvertFrom-Json",
    ];

    /// <summary>What the command line prints for a usage error: the reason on standard error, then the usage.</summary>
    public int Usage(string reason)
    {
        output.WriteErrorLine(reason);
        foreach (var line in UsageLines)
            output.WriteErrorLine(line);

        return ExitUsage;
    }

    /// <summary>Runs the command and logs it (command and exit code only, never the output).</summary>
    public async Task<int> RunAsync(CliCommand command, CancellationToken cancellationToken)
    {
        int code;
        try
        {
            code = command.Kind switch
            {
                CliCommandKind.Help => Help(),
                CliCommandKind.List => await ListAsync(command, cancellationToken),
                CliCommandKind.Install => await InstallAsync(command, cancellationToken),
                CliCommandKind.Cleanup => await CleanupAsync(command, cancellationToken),
                _ => Usage("unknown command"),
            };
        }
        catch (OperationCanceledException)
        {
            output.WriteErrorLine("stopped");
            code = ExitFailed;
        }
        catch (Exception ex)
        {
            // A command that breaks unexpectedly says so briefly; the detail belongs in the log.
            logging.Error("cli: the command failed", ex);
            output.WriteErrorLine("failed: " + CliText.OneLine(ex.Message));
            code = ExitFailed;
        }

        logging.Info($"cli: {Describe(command)} exit {code}");
        return code;
    }

    private int Help()
    {
        foreach (var line in UsageLines)
            output.WriteLine(line);

        return ExitDone;
    }

    /// <summary>The command for the log: the switch and its kind, never an id or a profile name.</summary>
    private static string Describe(CliCommand command) => command.Kind switch
    {
        CliCommandKind.List => $"--list {command.ListTarget.ToString().ToLowerInvariant()}{(command.Json ? " --json" : string.Empty)}",
        CliCommandKind.Install => command.All
            ? $"--install all{(command.IncludeMajor ? " --include-major" : string.Empty)}"
            : $"--install {command.Ids.Count} id(s)",
        CliCommandKind.Cleanup => "--cleanup",
        _ => "--help",
    };
}
