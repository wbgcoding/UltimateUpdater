using System.IO;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Processes;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The "cleanup-hibernation" job inside the elevated worker: switches hibernation on or off with
/// <c>%windir%\System32\powercfg.exe /hibernate on|off</c>. The payload is a single JSON boolean; the program path
/// and the arguments are fixed here, so nothing the app (or anything on the pipe) sends can become a path or a
/// command line.
/// </summary>
internal static class HibernationWorker
{
    internal const string JobKind = "cleanup-hibernation";

    private const string FailedKey = "CleanupTargetFailed";

    /// <summary>Test seam: replaces the powercfg call and sees the arguments it would get.</summary>
    internal static readonly AsyncLocal<Func<IReadOnlyList<string>, Task<ProcessResult>>?> PowercfgForTest = new();

    private static string PowercfgPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "powercfg.exe");

    /// <summary>The fixed argument list for a switch position.</summary>
    internal static IReadOnlyList<string> ArgumentsFor(bool enable) => enable ? ["/hibernate", "on"] : ["/hibernate", "off"];

    /// <summary>The arguments for a payload, or null when the payload is anything but a JSON true or false.</summary>
    internal static IReadOnlyList<string>? ArgumentsFor(JsonElement payload) => payload.ValueKind switch
    {
        JsonValueKind.True => ArgumentsFor(true),
        JsonValueKind.False => ArgumentsFor(false),
        _ => null,
    };

    public static async Task RunJobAsync(
        JsonElement payload, StreamWriter writer, string jobId, LoggingService logging, CancellationToken cancellationToken)
    {
        var success = false;
        if (ArgumentsFor(payload) is not { } arguments)
        {
            logging.Warn("Hibernation switch refused: the payload is not a boolean.");
        }
        else
        {
            var result = PowercfgForTest.Value is { } fake
                ? await fake(arguments)
                : await ProcessRunner.RunAsync(PowercfgPath, arguments, TimeSpan.FromMinutes(2), cancellationToken);
            success = result.ExitCode == 0 && !result.TimedOut;
            logging.Info($"powercfg {string.Join(' ', arguments)} finished with exit code {result.ExitCode}.");
        }

        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage
        {
            Type = "result", SourceId = "hibernation", Success = success, Error = success ? null : FailedKey,
        });
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
    }
}
