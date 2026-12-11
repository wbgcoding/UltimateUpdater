using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Processes;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The two restore jobs inside the elevated worker. Neither takes a file or a path from the app:
/// <c>cleanup-restore-registry</c> carries a backup NAME and key paths; the values are re-read here from the protected
/// administrator copy the elevated cleanup kept (never from the user-writable backup), every key re-validated against
/// the Uninstall roots, and only ever CREATES a key that does not exist today (an existing key is never touched, a
/// failed write removes the half-made key again);<c>cleanup-restore-drivers</c> carries the staging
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
    /// Restores the named machine (HKLM) keys from the protected copy the elevated cleanup kept for that backup. The
    /// job's only inputs are the backup NAME and key paths; the values come from the copy, read here after all three
    /// folder levels are proven to be the administrator-only folders, never from the user's own backup file (which a
    /// same-user process can rewrite). No copy, or an untrusted one, refuses everything; a path the copy does not hold
    /// is refused on its own. What is selected still passes every record check of <see cref="CleanupRestoreApply"/>:
    /// the Uninstall roots, value types, shapes and sizes, and a per-user (HKCU) path is refused (the app restores
    /// that itself, unelevated).
    /// </summary>
    internal static CleanupRestoreMessage RestoreRegistry(
        CleanupRestoreRegistryJob? job, IRestoreRegistryStore store, LoggingService logging, CancellationToken cancellationToken)
    {
        var result = new CleanupRestoreMessage { Type = "result" };
        var name = job?.BackupName;
        if (!CleanupRestoreService.IsRegistryBackupName(name))
        {
            logging.Warn("Registry restore refused: the backup name is not a registry backup name.");
            Add(result, "refused", "(job)", "the backup name is not a registry backup name");
            return result;
        }

        var paths = job!.KeyPaths;
        if (paths is null || paths.Count == 0 || paths.Count > CleanupRestoreRules.MaxKeys)
        {
            Add(result, "refused", "(job)", paths is { Count: > 0 } ? "the job is larger than a restore may be" : "the job has no key paths");
            return result;
        }

        var copy = RegistryMachineBackup.ReadPinned(name!, logging);
        if (copy.Status != RegistryMachineBackup.ReadStatus.Ok)
        {
            var reason = copy.Status == RegistryMachineBackup.ReadStatus.Missing
                ? "no protected copy of the machine keys exists for this backup"
                : "the protected copy of the machine keys is not trusted";
            logging.Warn($"Registry restore refused: {reason}.");
            Add(result, "refused", "(job)", reason);
            return result;
        }

        var held = copy.Keys.GroupBy(k => k.KeyPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var selected = new List<RestoreKeyDto?>();
        foreach (var path in paths)
        {
            var subject = path is null ? string.Empty : path.Length > 300 ? path[..300] : path;
            if (path is not null && held.TryGetValue(path, out var key))
            {
                selected.Add(key);
                continue;
            }

            // A path that is not an HKLM Uninstall path gets its real reason from the shared checks below, so the
            // user hive stays "refused as per-user"; only a well-formed machine path is "not in the copy".
            if (path is not null && CleanupRestoreRules.KeyPathRefusal(path) is null && path.StartsWith(@"HKLM\", StringComparison.Ordinal))
            {
                logging.Warn($"Registry restore: '{subject}' refused; the protected copy does not hold it.");
                Add(result, "refused", subject, "the protected copy does not hold this key");
                continue;
            }

            selected.Add(new RestoreKeyDto { KeyPath = path ?? string.Empty });
        }

        var applied = CleanupRestoreApply.Run(
            selected, @"HKLM\", "a per-user key is restored by the app itself, never by the elevated helper", store, logging,
            cancellationToken);
        return CleanupRestoreApply.Combine(result, applied);
    }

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

        // All three levels (the app folder, driver-backups, the backup) are pinned and must be the administrator-only
        // folders this code makes; the pins hold until the end, so nothing on the way is swapped while we install.
        var folder = Path.GetFullPath(DriverBackupStaging.ResolveExistingPath(name!));
        var root = Path.GetDirectoryName(folder)!;
        using var pin = DriverBackupStaging.PinMachineQuarantine(root, name, logging, "Driver restore", usersCanRead: true);
        if (pin is null)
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

        // Every INF and CAT must still be the file the cleanup recorded when it exported the package; a changed or
        // added one ends the whole restore before any program runs.
        var hashes = DriverBackupHashes.Manifest.Load(folder);
        if (hashes is null)
        {
            logging.Warn("Driver restore refused: the backup has no hash list.");
            Add(result, "refused", name!, "the backup has no recorded hash list");
            return result;
        }

        foreach (var file in DriverBackupHashes.PackageFiles(folder))
        {
            if (hashes.Check(file) is { } mismatch)
            {
                var shown = Path.GetFileName(file);
                logging.Warn($"Driver restore refused: '{shown}' {mismatch}.");
                Add(result, "refused", name!, $"'{shown}': {mismatch}");
                return result;
            }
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

            if (hashes.Check(full) is { } changed)
            {
                logging.Warn($"Driver restore: '{display}' refused; {changed}.");
                Add(result, "refused", display, changed);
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
