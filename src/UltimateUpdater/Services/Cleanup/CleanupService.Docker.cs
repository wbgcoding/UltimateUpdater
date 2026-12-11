using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    /// <summary>The detail row of the Docker target: not a path, only a stable name the row can be unticked by.</summary>
    internal const string DockerEntryPath = "docker:build-cache";

    /// <summary>How long the measurement may take; a Docker that does not answer is "not available".</summary>
    internal static readonly TimeSpan DockerQueryTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long the cleanup waits for Docker to prune its build cache; past it Docker is left to finish.</summary>
    internal static readonly TimeSpan DockerPruneTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Docker is always asked on this machine's own engine: the default context, with the
    /// <c>DOCKER_HOST</c> variable emptied for the child. Another context or host (a remote engine, a shared
    /// build host) is never measured or pruned from here.</summary>
    internal static readonly string[] DockerLocalEngine = ["--context", "default"];

    private static readonly IReadOnlyDictionary<string, string> DockerEnvironment =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["DOCKER_HOST"] = string.Empty };

    private static readonly string[] DockerMeasureArguments = [.. DockerLocalEngine, "system", "df", "--format", "{{json .}}"];

    /// <summary>The one prune command: the build cache only. Never <c>system prune</c>, never images, containers
    /// or volumes. <c>--all</c> is what makes it match the measured figure: <c>docker system df</c> counts every
    /// unused build record as reclaimable, while a plain prune removes only the dangling ones. (Docker's own
    /// <c>--all</c> here means every unused build cache record, not images.)</summary>
    internal static readonly string[] DockerPruneArguments = [.. DockerLocalEngine, "builder", "prune", "--force", "--all"];

    /// <summary>
    /// Measures Docker's build cache with <c>docker system df</c>. Read only. A Docker that is not installed,
    /// not running or does not answer in time gives one row that says so, and nothing is started to change that.
    /// </summary>
    private CleanupScanResult ScanDockerBuildCache(CancellationToken cancellationToken)
    {
        var bytes = ReadDockerBuildCacheBytesAsync(cancellationToken).GetAwaiter().GetResult();
        if (bytes is not { } reclaimable)
        {
            return new CleanupScanResult(0, 0, 0)
            {
                Entries = [DockerEntry(LocalizationService.Instance["CleanupDockerNotRunning"], 0)],
            };
        }

        return new CleanupScanResult(reclaimable, reclaimable > 0 ? 1 : 0, 0)
        {
            Entries = reclaimable > 0
                ? [DockerEntry(LocalizationService.Instance["CleanupDockerBuildCache"], reclaimable)]
                : [],
        };
    }

    private static CleanupEntry DockerEntry(string displayName, long bytes) => new(
        DockerEntryPath, displayName, bytes, bytes > 0 ? 1 : 0, DateTimeOffset.MinValue, DateTimeOffset.MinValue,
        CleanupEntryType.Cache);

    /// <summary>
    /// Runs <c>docker builder prune --force --all</c> through the trusted tool lookup, unelevated and only when Docker
    /// answers. Whatever the command freed is what the build cache holds less afterwards, measured again, so a
    /// prune that said yes but left the cache alone is not credited.
    /// </summary>
    private async Task<CleanupOutcome> CleanDockerBuildCacheAsync(
        CleanupTarget target, IReadOnlyCollection<string>? excludedEntryPaths, CancellationToken cancellationToken)
    {
        if (target.NeedsElevation || ElevationService.IsElevatedWorkerProcess || ElevationService.IsElevated)
        {
            logging.Warn($"Cleanup: '{target.Id}' was left as it is; an elevated run never starts Docker.");
            return CleanupOutcome.Failure();
        }

        // Unticked in the detail list: a whole-cache prune cannot keep it, so nothing runs.
        if (excludedEntryPaths is not null && excludedEntryPaths.Contains(DockerEntryPath, StringComparer.OrdinalIgnoreCase))
            return new CleanupOutcome(0, 0, 0);

        var before = await ReadDockerBuildCacheBytesAsync(cancellationToken);
        if (before is not { } beforeBytes)
            return new CleanupOutcome(0, 0, 0, SkipKey: "CleanupDockerNotRunning");

        if (beforeBytes == 0 || TrustedToolResolver("docker") is not { } tool)
            return new CleanupOutcome(0, 0, 0);

        ProcessResult result;
        try
        {
            result = await ToolRunner(tool, DockerPruneArguments, DockerPruneTimeout, cancellationToken, DockerEnvironment);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException or UnauthorizedAccessException)
        {
            logging.Warn($"Cleanup: docker builder prune could not be started: {ex.Message}");
            return CleanupOutcome.Failure();
        }

        if (result.TimedOut)
            return new CleanupOutcome(0, 0, 0, TimedOut: true);

        if (result.ExitCode != 0)
            return CleanupOutcome.Failure(result.ExitCode);

        var after = await ReadDockerBuildCacheBytesAsync(cancellationToken);
        var freed = Math.Max(0, beforeBytes - (after ?? beforeBytes));
        return new CleanupOutcome(freed, freed > 0 ? 1 : 0, 0);
    }

    /// <summary>The reclaimable size of the build cache line of <c>docker system df</c>; null when Docker is not
    /// installed, not running, answers too slowly or answers something unreadable. A Docker without a build cache
    /// line reads as zero.</summary>
    private async Task<long?> ReadDockerBuildCacheBytesAsync(CancellationToken cancellationToken)
    {
        // A docker found on %PATH% may sit in a user-writable folder: an elevated app never runs it, not even to
        // measure (the prune and the directory command rule refuse the same case).
        if (ElevationService.IsElevatedWorkerProcess || ElevationService.IsElevated)
            return null;

        if (TrustedToolResolver("docker") is not { } tool)
            return null;

        try
        {
            var result = await ToolRunner(tool, DockerMeasureArguments, DockerQueryTimeout, cancellationToken, DockerEnvironment);
            if (result.TimedOut || result.ExitCode != 0)
                return null;

            return ParseDockerBuildCacheBytes(result.StandardOutput);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException or UnauthorizedAccessException)
        {
            logging.Info($"Cleanup: docker system df could not be run: {ex.Message}");
            return null;
        }
    }

    /// <summary>One JSON object per line; the build cache is the one whose Type is "Build Cache" and its
    /// Reclaimable text reads like "1.2GB (100%)". Null when no line could be read at all.</summary>
    internal static long? ParseDockerBuildCacheBytes(string output)
    {
        var readable = false;
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    continue;

                readable = true;
                if (!document.RootElement.TryGetProperty("Type", out var type)
                    || !string.Equals(type.GetString(), "Build Cache", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return document.RootElement.TryGetProperty("Reclaimable", out var reclaimable)
                    && reclaimable.ValueKind == JsonValueKind.String
                    && ParseDockerSize(reclaimable.GetString()) is { } size
                        ? size
                        : 0;
            }
            catch (JsonException)
            {
                // a line that is not JSON (a warning of the CLI) is ignored
            }
        }

        return readable ? 0 : null;
    }

    [GeneratedRegex(@"^\s*(?<n>[0-9]+(?:\.[0-9]+)?)\s*(?<u>[kKMGTP]?i?B)\b", RegexOptions.CultureInvariant)]
    private static partial Regex DockerSizeText();

    /// <summary>Docker prints sizes like "0B", "12.5kB", "1.2GB" (decimal) or "3MiB" (binary).</summary>
    internal static long? ParseDockerSize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || DockerSizeText().Match(text) is not { Success: true } match)
            return null;

        if (!double.TryParse(match.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return null;

        var unit = match.Groups["u"].Value;
        var binary = unit.Contains('i');
        var factor = char.ToUpperInvariant(unit[0]) switch
        {
            'K' => binary ? 1024d : 1000d,
            'M' => binary ? 1024d * 1024 : 1_000_000d,
            'G' => binary ? 1024d * 1024 * 1024 : 1_000_000_000d,
            'T' => binary ? Math.Pow(1024, 4) : 1e12,
            'P' => binary ? Math.Pow(1024, 5) : 1e15,
            _ => 1d,
        };

        return (long)Math.Round(number * factor);
    }
}
