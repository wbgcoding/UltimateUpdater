using System.IO;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Install;
using UltimateUpdater.Services.Processes;
using UltimateUpdater.Services.Sources.Windows;

namespace UltimateUpdater.Services.Uninstall;

/// <summary>
/// Machine-scope removals, run by the elevated worker. Only the entry key, the method and (for winget) the id
/// cross the pipe; the worker reads the command itself and plans again (see <see cref="ProgramUninstallWorker"/>).
/// A session that cannot be started or that ended early is a result with no exit code, never a guess.
/// </summary>
public sealed class ElevatedUninstallExecutor(ElevatedHost host, LoggingService logging) : IUninstallExecutor
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>True when the worker's error says it ended the removal for sitting still. The text only picks a message.</summary>
    internal static bool ReportsStall(string? error) =>
        error?.Contains(InstallerStalledException.UninstallWaitedMarker, StringComparison.Ordinal) == true;

    public async Task<UninstallExecutionResult> RunAsync(
        InstalledProgramEntry entry, UninstallPlan plan, CancellationToken cancellationToken, CancellationToken stopWhenIdle)
    {
        var job = new UninstallProgramJob
        {
            Key = entry.Key,
            Method = plan.Method.ToString(),
            WingetId = plan.Method == UninstallMethod.Winget ? entry.WingetId : null,
        };

        InstallProgressMessage? result = null;
        var reachedDone = false;

        bool OnLine(string line)
        {
            InstallProgressMessage? message = null;
            try
            {
                message = JsonSerializer.Deserialize<InstallProgressMessage>(line, JsonOptions);
            }
            catch (JsonException)
            {
                // hostile-input rule: a malformed worker line is ignored, never fatal
            }

            switch (message?.Type)
            {
                case "done":
                    reachedDone = true;
                    return false;
                case "log":
                    logging.Info($"worker: {message.Status}");
                    break;
                case "result":
                    result = message;
                    break;
            }

            return true;
        }

        var ok = await host.RunAsync("uninstall-program", job, OnLine, cancellationToken, stopWhenIdle: stopWhenIdle,
            summary: new ElevationSummary(0, 1, 0, 0));
        if (cancellationToken.IsCancellationRequested)
            return new UninstallExecutionResult(result?.ExitCode, result?.Detail, Cancelled: true);

        // The worker ended a removal that sat still; it says so in the error's own words (data, only picks a message).
        if (result is not null && ReportsStall(result.Error))
            return ToExecutionResult(result);

        if (!ok || !reachedDone)
            return new UninstallExecutionResult(null, "The elevated helper is not available.");

        return result is null ? new UninstallExecutionResult(null) : ToExecutionResult(result);
    }

    /// <summary>The text of a removal that ran out of time; the in-process path says the same.</summary>
    internal const string TimedOutDetail = "The uninstaller did not finish in time.";

    /// <summary>What a worker's "result" line means to the run. A timeout is the explicit flag, read exactly like
    /// the in-process path reads one (no exit code, the timeout reason); a stall is told by the error's words.</summary>
    internal static UninstallExecutionResult ToExecutionResult(InstallProgressMessage result)
    {
        if (result.TimedOut)
            return new UninstallExecutionResult(null, TimedOutDetail);

        if (ReportsStall(result.Error))
            return new UninstallExecutionResult(null, result.Error, Stalled: true);

        return new UninstallExecutionResult(result.ExitCode, result.Detail ?? result.Error);
    }
}

/// <summary>Removals that need no administrator rights (user-scope setups, Store apps), run in this process.</summary>
public sealed class InProcessUninstallExecutor(LoggingService logging) : IUninstallExecutor
{
    public async Task<UninstallExecutionResult> RunAsync(
        InstalledProgramEntry entry, UninstallPlan plan, CancellationToken cancellationToken, CancellationToken stopWhenIdle)
    {
        // The machine lane owns every plan that needs elevation; an unelevated launch of one would simply fail
        // half way, so it is refused here instead.
        if (plan.Elevated)
            throw new InvalidOperationException("An elevated plan is not run in the unelevated process.");

        try
        {
            var result = await UninstallExecution.RunAsync(
                plan, line => logging.Info($"uninstall: {line}"), cancellationToken, logging, stopWhenIdle);
            return result.TimedOut
                ? new UninstallExecutionResult(null, ElevatedUninstallExecutor.TimedOutDetail)
                : new UninstallExecutionResult(
                    result.ExitCode, ToolOutput.Summarize(result.StandardOutput, result.StandardError, result.ExitCode));
        }
        catch (InstallerStalledException ex)
        {
            return new UninstallExecutionResult(null, ex.Message, Stalled: true);
        }
        catch (Exception ex) when (ex is UntrustedToolException or Security.DeniedCommandException)
        {
            return new UninstallExecutionResult(null, ex.Message);
        }
    }
}

/// <summary>
/// Looks the entry up again after its removal: a program entry is gone when its key no longer lists under its
/// Uninstall root, a Store app when it is no longer in the package list. Some setups finish after they exit, so a
/// positive answer is awaited a few times; a list that cannot be read counts as not gone, never as removed.
/// </summary>
public sealed class UninstallGoneCheck(
    IRegistryView registry, IAppxPackageSource appx, int attempts = 5, TimeSpan? delay = null,
    string? windowsDirectory = null)
{
    private readonly TimeSpan _delay = delay ?? TimeSpan.FromMilliseconds(1500);

    public async Task<bool> IsGoneAsync(InstalledProgramEntry entry, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (await IsGoneOnceAsync(entry, cancellationToken))
                return true;

            if (attempt < attempts - 1)
                await Task.Delay(_delay, cancellationToken);
        }

        return false;
    }

    private async Task<bool> IsGoneOnceAsync(InstalledProgramEntry entry, CancellationToken cancellationToken)
    {
        // A driver package is published as %windir%\INF\oemNN.inf; pnputil removes that file with the package.
        if (entry.Kind == UninstallEntryKind.Driver)
        {
            return DriverUninstallDiscovery.PackageNameOf(entry.Key) is { } packageName
                   && !File.Exists(Path.Combine(
                       windowsDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", packageName));
        }

        // An update is gone when the servicing stack no longer lists it as installed; an unreadable list is never gone.
        if (entry.Kind == UninstallEntryKind.WindowsUpdate)
        {
            return WindowsUpdateDiscovery.IdentityOf(entry.Key) is { } identity
                   && WindowsUpdateDiscovery.IsGone(registry, identity);
        }

        if (entry.Kind == UninstallEntryKind.StoreApp)
        {
            var apps = await appx.ReadAsync(cancellationToken);
            return apps is not null
                   && !apps.Any(a => string.Equals(a.PackageFullName, entry.PackageFullName, StringComparison.OrdinalIgnoreCase));
        }

        var split = entry.Key.LastIndexOf('\\');
        if (split <= 0)
            return false;

        var parent = entry.Key[..split];
        var leaf = entry.Key[(split + 1)..];

        // An unreadable parent is not an absent entry: only a list that was really read can say "gone".
        IReadOnlyList<string>? siblings;
        try
        {
            siblings = registry.TrySubKeyNames(parent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            siblings = null;
        }

        return siblings is not null && !siblings.Contains(leaf, StringComparer.OrdinalIgnoreCase);
    }
}
