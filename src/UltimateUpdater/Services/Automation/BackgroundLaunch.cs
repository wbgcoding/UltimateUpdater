using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// The command line of a hidden scheduled run: <c>--background &lt;job&gt;</c>, started by a Task Scheduler task or by
/// the background service. Pure parsing, so it can be tested without a process. The job id ends up in the log and
/// selects what runs, so only the known shapes pass; anything else ends the process before any window exists.
/// </summary>
internal sealed partial class BackgroundLaunch
{
    internal const string Argument = "--background";

    /// <summary>Process exit code of a start whose job id was refused.</summary>
    internal const int BadArgumentExitCode = 2;

    /// <summary>How long a run waits for a held-back condition (battery, metered line, busy user) before it gives up.</summary>
    internal static readonly TimeSpan MaxConditionWait = TimeSpan.FromHours(4);

    /// <summary>How long the process stays after the last balloon, so a click on it still finds a live icon.</summary>
    internal static readonly TimeSpan DefaultLinger = TimeSpan.FromMinutes(15);

    [GeneratedRegex("^(scan|update|cleanup-[a-z0-9-]{1,40}|task-[a-z0-9-]{1,40}|startup-guard)$")]
    private static partial Regex JobIdPattern();

    private BackgroundLaunch(string jobId) => JobId = jobId;

    public string JobId { get; }

    /// <summary>True when the command line asks for a background run at all (valid or not).</summary>
    internal static bool IsRequested(IReadOnlyList<string> args) =>
        args.Any(arg => string.Equals(arg, Argument, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <c>--background</c> must be followed by exactly one job id. Other switches (for example a test flag starting
    /// with two dashes) are ignored; a second bare word after the id is not.
    /// </summary>
    internal static bool TryParse(IReadOnlyList<string> args, out BackgroundLaunch? launch)
    {
        launch = null;
        var index = -1;
        for (var i = 0; i < args.Count; i++)
        {
            if (!string.Equals(args[i], Argument, StringComparison.OrdinalIgnoreCase))
                continue;

            // twice is a malformed command line
            if (index >= 0)
                return false;

            index = i;
        }

        if (index < 0 || index + 1 >= args.Count)
            return false;

        var id = args[index + 1];
        if (!JobIdPattern().IsMatch(id))
            return false;

        for (var i = index + 2; i < args.Count; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
                return false;
        }

        launch = new BackgroundLaunch(id);
        return true;
    }

    /// <summary>
    /// The linger time. Debug builds read <c>UU_BACKGROUND_LINGER_SECONDS</c> so a VM check does not wait a quarter of
    /// an hour; a Release build ignores the variable.
    /// </summary>
    internal static TimeSpan ResolveLinger(string? seconds)
    {
#if DEBUG
        if (int.TryParse(seconds, out var value) && value is >= 0 and <= 3600)
            return TimeSpan.FromSeconds(value);
#else
        _ = seconds;
#endif
        return DefaultLinger;
    }

    /// <summary>How long a run that showed no balloon stays after its job: only enough for a late result to arrive.
    /// Without a balloon nothing is left to click, and the copy holds the single-instance lock, so a normal start
    /// would be refused while it idles.</summary>
    internal static readonly TimeSpan NoBalloonGrace = TimeSpan.FromSeconds(5);

    /// <summary>The idle time after which a finished run ends: the full linger when a balloon was shown (a click on
    /// it must still find a live icon), otherwise <see cref="NoBalloonGrace"/> at most.</summary>
    internal static TimeSpan LingerAfterJob(TimeSpan linger, bool balloonShown) =>
        balloonShown || linger <= NoBalloonGrace ? linger : NoBalloonGrace;

    internal static TimeSpan Linger() => ResolveLinger(Environment.GetEnvironmentVariable("UU_BACKGROUND_LINGER_SECONDS"));
}
