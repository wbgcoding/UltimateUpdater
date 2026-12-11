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
/// A per-user (HKCU) record is refused when this worker's account is not the signed-in user, like the cleanup jobs.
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

    /// <summary>Test seam: the worker's own SID. Per async flow.</summary>
    internal static readonly AsyncLocal<string?> WorkerSidForTest = new();

    public static async Task RunJobAsync(
        string kind, JsonElement payload, StreamWriter writer, string jobId, LoggingService logging, CancellationToken cancellationToken)
    {
        CleanupRestoreMessage result;
        try
        {
            result = kind == RegistryJobKind
                ? RestoreRegistry(Deserialize<CleanupRestoreRegistryJob>(payload), StoreForTest.Value ?? new RegistryRestoreStore(),
                    WorkerSidForTest.Value ?? RecycleBinScanner.TryGetOwnSid(), logging, cancellationToken)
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
    /// Validates every record and writes the ones that pass through <paramref name="store"/>. A record outside the
    /// roots, with a value type or size that is not restored, or a per-user record for a foreign worker account is
    /// refused with its own reason and nothing of it is written; the others in the same job still restore.
    /// </summary>
    internal static CleanupRestoreMessage RestoreRegistry(
        CleanupRestoreRegistryJob? job, IRestoreRegistryStore store, string? workerSid, LoggingService logging,
        CancellationToken cancellationToken)
    {
        var result = new CleanupRestoreMessage { Type = "result" };
        if (job is null || job.Keys is null)
        {
            Add(result, "refused", "(job)", "the job has no records");
            return result;
        }

        if (job.Keys.Count > CleanupRestoreRules.MaxKeys
            || job.Keys.Sum(k => (long)(k?.Values?.Sum(v => (long)(v?.Data?.Length ?? 0)) ?? 0)) > CleanupRestoreRules.MaxTotalDataBytes)
        {
            Add(result, "refused", "(job)", "the job is larger than a restore may be");
            logging.Warn("Registry restore refused: the job is larger than allowed.");
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = job.Keys
            .Where(k => k is not null)
            .OrderBy(k => CleanupRestoreRules.DepthOf(k.KeyPath ?? string.Empty))
            .ToList();

        foreach (var key in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = key.KeyPath ?? string.Empty;
            var subject = path.Length > 300 ? path[..300] : path;

            var refusal = CleanupRestoreRules.KeyPathRefusal(path);
            if (refusal is null && !seen.Add(path))
                refusal = "the key is listed twice";

            if (refusal is null && path.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)
                && CleanupWorker.IsForeignUser(job.CallerSid, workerSid))
            {
                var foreign = CleanupWorker.ForeignUserReason(subject);
                logging.Warn(foreign);
                Add(result, "refused", subject, foreign);
                continue;
            }

            refusal ??= ValuesRefusal(key);
            if (refusal is not null)
            {
                logging.Warn($"Registry restore: '{subject}' refused; {refusal}.");
                Add(result, "refused", subject, refusal);
                continue;
            }

            var outcome = store.Create(key, logging);
            switch (outcome.Kind)
            {
                case RestoreCreateKind.Created:
                    logging.Info($"Registry restore: '{path}' restored.");
                    Add(result, "restored", path, null);
                    break;
                case RestoreCreateKind.AlreadyPresent:
                    Add(result, "present", path, null);
                    break;
                default:
                    logging.Warn($"Registry restore: '{path}' not restored; {outcome.Reason}.");
                    Add(result, "failed", path, outcome.Reason ?? "it could not be written");
                    break;
            }
        }

        return result;
    }

    private static string? ValuesRefusal(RestoreKeyDto key)
    {
        if (key.Values is null)
            return "the key has no value list";

        if (key.Values.Count > CleanupRestoreRules.MaxValuesPerKey)
            return "the key has too many values";

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in key.Values)
        {
            if (value is null || value.Name is null || value.Data is null)
                return "a value is incomplete";

            if (CleanupRestoreRules.ValueRefusal(value) is { } reason)
                return reason;

            if (!names.Add(value.Name))
                return "a value is listed twice";
        }

        return null;
    }

    private static void Add(CleanupRestoreMessage message, string outcome, string subject, string? reason)
    {
        switch (outcome)
        {
            case "restored": message.Restored++; break;
            case "present": message.AlreadyPresent++; break;
            case "refused": message.Refused++; break;
            default: message.Failed++; break;
        }

        message.Items.Add(new RestoreItemResult { Outcome = outcome, Subject = subject, Reason = reason });
    }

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
