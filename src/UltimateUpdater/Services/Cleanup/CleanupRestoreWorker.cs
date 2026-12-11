using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Processes;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The two restore jobs inside the elevated worker. Neither takes a file or a path from the app:
/// <c>cleanup-restore-registry</c> carries parsed key records, every one re-validated here against the same Uninstall
/// roots the app filtered by, and only ever CREATES a key that does not exist today (an existing key is never
/// touched, a failed write removes the half-made key again); <c>cleanup-restore-drivers</c> carries the staging
/// folder's NAME, resolved under this process' own machine staging root, and runs the fixed
/// <c>%windir%\System32\pnputil.exe /add-driver &lt;inf&gt; /install</c> for each package inside it.
/// Only the machine hive (HKLM) is restored here; a per-user (HKCU) record is refused, the app restores that itself.
/// </summary>
internal static class CleanupRestoreWorker
{
    internal const string RegistryJobKind = "cleanup-restore-registry";

    internal const string DriversJobKind = "cleanup-restore-drivers";

    /// <summary>The most driver packages one restore installs.</summary>
    internal const int MaxDriverPackages = 200;

    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Test seam: replaces the registry writes (the validation stays real). Per async flow.</summary>
    internal static readonly AsyncLocal<IRestoreRegistryStore?> StoreForTest = new();

    public static async Task RunJobAsync(
        string kind, JsonElement payload, StreamWriter writer, string jobId, LoggingService logging, CancellationToken cancellationToken)
    {
        CleanupRestoreMessage result;
        try
        {
            result = kind == RegistryJobKind
                ? RestoreRegistry(Deserialize<CleanupRestoreRegistryJob>(payload), StoreForTest.Value ?? new RegistryRestoreStore(), logging, cancellationToken)
                : await RestoreDriversAsync(Deserialize<CleanupRestoreDriversJob>(payload), logging, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logging.Warn($"Restore job '{kind}' failed: {ex.Message}");
            result = new CleanupRestoreMessage
            {
                Type = "result", Failed = 1,
                Items = [new RestoreItemResult { Outcome = "failed", Subject = kind, Reason = "the job could not be run" }],
            };
        }

        ElevatedWorker.Send(writer, jobId, result);
        ElevatedWorker.Send(writer, jobId, new CleanupRestoreMessage { Type = "done" });
    }

    private static T? Deserialize<T>(JsonElement payload) where T : class =>
        payload.ValueKind == JsonValueKind.Object ? payload.Deserialize<T>(PayloadOptions) : null;

    // ---- registry ----

    /// <summary>
    /// Validates every record and writes the machine (HKLM) ones through <paramref name="store"/>. A record outside the
    /// roots, with a value type, shape or size that is not restored, or in the per-user hive (the app restores that
    /// itself, unelevated, in the user's own hive) is refused with its own reason and nothing of it is written; the
    /// others in the same job still restore.
    /// </summary>
    internal static CleanupRestoreMessage RestoreRegistry(
        CleanupRestoreRegistryJob? job, IRestoreRegistryStore store, LoggingService logging, CancellationToken cancellationToken) =>
        CleanupRestoreApply.Run(
            job?.Keys, @"HKLM\", "a per-user key is restored by the app itself, never by the elevated helper", store, logging,
            cancellationToken);

    private static void Add(CleanupRestoreMessage message, string outcome, string subject, string? reason) =>
        CleanupRestoreApply.Add(message, outcome, subject, reason);

    // ---- drivers ----

    private static string PnputilPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");

    /// <summary>
    /// Installs every driver package of one machine staging folder again. The folder is found by name under this
    /// process' own staging root and must still be exactly the folder this code creates (a real directory with the
    /// protected owner and ACL, no link on its way); each <c>.inf</c> must lie inside it and not be a link.
    /// </summary>
    internal static async Task<CleanupRestoreMessage> RestoreDriversAsync(
        CleanupRestoreDriversJob? job, LoggingService logging, CancellationToken cancellationToken)
    {
        var result = new CleanupRestoreMessage { Type = "result" };
        var name = job?.FolderName;
        if (!DriverBackupStaging.IsStagingName(name))
        {
            logging.Warn("Driver restore refused: the folder name is not a backup folder name.");
            Add(result, "refused", "(job)", "the folder name is not a backup folder name");
            return result;
        }

        var folder = Path.GetFullPath(DriverBackupStaging.ResolveExistingPath(name!));
        using var pin = CleanupSafety.TryLockForUse(folder);
        if (pin is null || !DriverBackupStaging.IsOurOwnNewFolder(pin, folder))
        {
            logging.Warn("Driver restore refused: the backup folder is missing or is not the protected folder this app made.");
            Add(result, "refused", name!, "the backup folder is missing or not trusted");
            return result;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
            MaxRecursionDepth = 6,
        };

        var prefix = folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var infs = Directory.EnumerateFiles(folder, "*.inf", options).Take(MaxDriverPackages + 1).ToList();
        if (infs.Count == 0)
        {
            Add(result, "failed", name!, "the backup holds no driver package");
            return result;
        }

        if (infs.Count > MaxDriverPackages)
        {
            Add(result, "refused", name!, "the backup holds more packages than a restore installs");
            return result;
        }

        foreach (var inf in infs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var full = Path.GetFullPath(inf);
            var display = full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full[prefix.Length..] : Path.GetFileName(full);
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || CleanupSafety.AncestryLeadsThroughLink(full))
            {
                logging.Warn($"Driver restore: '{display}' refused; it does not lie inside the backup folder.");
                Add(result, "refused", display, "the package is not inside the backup folder");
                continue;
            }

            var code = await DriverCleanupExecutor.RunPnputilForCodeAsync(
                PnputilPath, ["/add-driver", full, "/install"], logging, cancellationToken,
                failureMessage: $"Driver restore: pnputil could not install '{display}'.", timeout: TimeSpan.FromMinutes(5));
            if (code is { } c && DriverCleanupExecutor.IsPnputilSuccess(c))
            {
                logging.Info($"Driver restore: '{display}' installed.");
                Add(result, "restored", display, null);
            }
            else
            {
                Add(result, "failed", display, code is { } exit ? $"pnputil answered {exit}" : "pnputil could not be run");
            }
        }

        return result;
    }
}
