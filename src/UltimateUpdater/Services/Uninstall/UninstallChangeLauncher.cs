using System.Diagnostics;
using System.IO;
using System.Text;
using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Services.Uninstall;

/// <summary>
/// Starts the program of a Change or Repair plan: the vendor's own window, run as the user. The program is started by
/// its absolute path (never looked up on PATH, never through a shell), with the planner's argument list quoted back into
/// one command line by the Windows rules. It goes through the shell's launch so a setup that asks for administrator
/// rights shows the normal consent prompt itself; the app never runs it elevated.
/// </summary>
internal static class UninstallChangeLauncher
{
    /// <summary>How long the app waits for the window to close before it stops waiting (the program is never ended).</summary>
    internal static readonly TimeSpan WaitLimit = TimeSpan.FromHours(2);

    /// <summary>True when the program started. The wait for its end is cut short by <paramref name="cancellationToken"/>, which never ends the program.</summary>
    public static async Task<bool> RunAsync(UninstallPlan plan, LoggingService logging, CancellationToken cancellationToken)
    {
        if (!plan.IsRunnable || plan.Elevated || plan.Method is not (UninstallMethod.Change or UninstallMethod.Repair))
            return false;

        if (!Path.IsPathFullyQualified(plan.Executable) || !UriLauncher.IsDriveLetterPath(plan.Executable) || !File.Exists(plan.Executable))
        {
            logging.Warn("A change or repair was not started: the program is not an existing absolute path.");
            return false;
        }

        if (CommandDenyList.IsDenied(plan.Executable, plan.Arguments, out var reason))
        {
            logging.Warn($"A change or repair was refused: {reason}");
            return false;
        }

        try
        {
            var start = BuildStartInfo(plan);
            using var process = Process.Start(start);
            if (process is null)
                return true;

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(WaitLimit);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                // Stop waiting; the vendor window stays as it is.
            }

            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // A refused consent prompt is a Win32Exception too; either way nothing started.
            logging.Warn($"A change or repair could not be started: {ex.Message}");
            return false;
        }
    }

    internal static ProcessStartInfo BuildStartInfo(UninstallPlan plan)
    {
        // A shell launch (no inherited handles, so the shared launch lock is not needed): the program is named by its absolute path.
        var start = new ProcessStartInfo
        {
            FileName = plan.Executable,
            Arguments = JoinArguments(plan.Arguments),
            WorkingDirectory = Path.GetDirectoryName(plan.Executable) ?? string.Empty,
            UseShellExecute = true,
        };

        return start;
    }

    /// <summary>
    /// The arguments as one Windows command line, quoted so the program's own split (CommandLineToArgvW) returns exactly
    /// the same list: an argument with a space, tab or quote is wrapped, quotes get a backslash, and backslashes before a
    /// quote are doubled.
    /// </summary>
    internal static string JoinArguments(IReadOnlyList<string> arguments)
    {
        var line = new StringBuilder();
        foreach (var argument in arguments)
        {
            if (line.Length > 0)
                line.Append(' ');

            AppendQuoted(line, argument);
        }

        return line.ToString();
    }

    private static void AppendQuoted(StringBuilder line, string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0)
        {
            line.Append(argument);
            return;
        }

        line.Append('"');
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
                line.Append('\\', backslashes * 2 + 1);
            else
                line.Append('\\', backslashes);

            backslashes = 0;
            line.Append(c);
        }

        line.Append('\\', backslashes * 2);
        line.Append('"');
    }
}
