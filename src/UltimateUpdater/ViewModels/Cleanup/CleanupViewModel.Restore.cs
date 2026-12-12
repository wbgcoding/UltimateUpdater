using System.IO;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// "Restore" in the history: puts back what a registry or driver cleanup removed, from the backup that cleanup made.
// The unelevated app reads and filters the backup itself; the elevated helper gets parsed records (or a folder name)
// and re-validates them (CleanupRestoreWorker).
public partial class CleanupViewModel
{
    /// <summary>The history areas a restore exists for: the registry row and the driver row, the two that back up before they delete.</summary>
    internal static bool HasRestore(string areaId) => areaId is "registry-orphaned-uninstall" or "driver-cleanup";

    /// <summary>The name a finished run keeps for its backup, only for the rows that have a restore and only when
    /// the name has exactly the shape this app gives its backups (never a path).</summary>
    internal static string? BackupReferenceFor(string areaId, string? reference) => areaId switch
    {
        "registry-orphaned-uninstall" when CleanupRestoreService.IsRegistryBackupName(reference) => reference,
        "driver-cleanup" when DriverBackupStaging.IsStagingName(reference) => reference,
        _ => null,
    };

    /// <summary>Test seam: replaces the confirmation (headline, body); true = go ahead.</summary>
    internal Func<string, string, bool>? ConfirmRestoreOverride { get; set; }

    /// <summary>Test seam: replaces the elevated job. Gets the job kind and its payload object, answers the helper's
    /// result line, or null when the helper could not be reached.</summary>
    internal Func<string, object, CancellationToken, Task<CleanupRestoreMessage?>>? RunRestoreJobOverride { get; set; }

    /// <summary>Test seam: replaces the registry writes of the user's own hive (the validation stays real).</summary>
    internal IRestoreRegistryStore? RestoreUserStoreOverride { get; set; }

    /// <summary>Test seam: replaces the read of the protected machine copy (by backup name).</summary>
    internal Func<string, RegistryMachineBackup.ReadResult>? RestoreMachineCopyOverride { get; set; }

    /// <summary>Test seam: the existence check for a key (the real registry by default).</summary>
    internal Func<string, bool>? RestoreKeyExistsOverride { get; set; }

    /// <summary>Test seam: the folders a registry backup is looked for in (the settings folder, then the default).</summary>
    internal Func<IReadOnlyList<string>>? RestoreBackupFoldersOverride { get; set; }

    private IReadOnlyList<string> RestoreBackupFolders() =>
        RestoreBackupFoldersOverride?.Invoke()
        ?? new[] { _settings.Current.RegistryCleanup.BackupFolder, RegistryCleanupSettings.DefaultBackupFolder }
            .Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private string? FindRegistryBackup(string? name) =>
        RestoreBackupFolders().Select(f => CleanupRestoreService.RegistryBackupFile(f, name)).FirstOrDefault(f => f is not null);

    /// <summary>Whether the backup a history area points at is still there.</summary>
    internal bool RestoreBackupExists(CleanupHistoryArea area) => area.Id switch
    {
        "registry-orphaned-uninstall" => FindRegistryBackup(area.BackupReference) is not null,
        "driver-cleanup" => CleanupRestoreService.DriverBackupExists(area.BackupReference),
        LeftoverAreaId => QuarantineAvailable(area),
        _ => false,
    };

    /// <summary>True while one restore is running (its question, the helper's job): a second click on any Restore button does nothing until it ends.</summary>
    private bool _restoreInFlight;

    /// <summary>A restore rewrites registry keys and driver packages; a cleanup started beside it would race that, so Clean waits for it (see <see cref="CanClean"/>).</summary>
    private void SetRestoreInFlight(bool value)
    {
        _restoreInFlight = value;
        OnPropertyChanged(nameof(CanClean));
    }

    /// <summary>Restores one history area and answers the line the row shows under it.</summary>
    internal async Task<string> RestoreFromHistoryAsync(CleanupHistoryArea area)
    {
        // The leftover programs area is restored from the shared quarantine (its folder names), the other two from a backup (its name).
        var fromQuarantine = HasQuarantineFolders(area);
        if (!fromQuarantine && (!HasRestore(area.Id) || area.BackupReference is null))
            return string.Empty;

        if (_runClaimed || _restoreInFlight)
            return string.Empty;

        // The same process-wide gate as a cleanup run: an automatic run holding it must not overlap the restore's writes.
        var lease = CleanupRunGate.TryEnter("restore");
        if (lease is null)
            return Loc["CleanupBusyAutomatic"];

        SetRestoreInFlight(true);
        try
        {
            if (fromQuarantine)
                return await RestoreQuarantinedAsync(area);

            return area.Id == "driver-cleanup"
                ? await RestoreDriversAsync(area.BackupReference!)
                : await RestoreRegistryAsync(area.BackupReference!);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logging.Warn($"Cleanup restore failed: {ex.Message}");
            return Loc["CleanupTargetFailed"];
        }
        finally
        {
            SetRestoreInFlight(false);
            lease.Dispose();
        }
    }

    private async Task<string> RestoreRegistryAsync(string backupName)
    {
        var file = FindRegistryBackup(backupName);
        if (file is null)
            return Loc["CleanupRestoreBackupMissing"];

        var exists = RestoreKeyExistsOverride ?? RegistryCleanupScanner.KeyExists;
        var plan = await Task.Run(() => CleanupRestoreService.PlanRegistry(file, exists, RestoreMachineCopyOverride));
        if (plan is null)
            return Loc["CleanupRestoreBackupMissing"];

        var unavailable = plan.MachineUnavailable > 0
            ? $" {string.Format(Loc["CleanupRestoreMachineUnavailable"], plan.MachineUnavailable)}"
            : string.Empty;
        if (plan.Keys.Count == 0)
            return string.Format(Loc["CleanupRestoreDone"], 0, plan.AlreadyPresent) + unavailable;

        var headline = string.Format(Loc["CleanupRestoreConfirmHeadline"], plan.EntryCount);
        var body = ConfirmationBody(plan);
        var confirmed = ConfirmRestoreOverride?.Invoke(headline, body)
            ?? Dialogs.Confirm(headline, body, Loc["CleanupRestoreFromHistory"]);
        if (!confirmed)
            return string.Empty;

        // The user's own hive is restored here, unelevated: the elevated helper gains nothing writing it and refuses it.
        var userKeys = plan.Keys.Where(k => k.KeyPath.StartsWith(@"HKCU\", StringComparison.Ordinal)).ToList();
        var machineKeys = plan.Keys.Except(userKeys).ToList();
        var userResult = userKeys.Count == 0
            ? new CleanupRestoreMessage { Type = "result" }
            : await Task.Run(() => CleanupRestoreApply.Run(
                [.. userKeys], @"HKCU\", "a machine key is restored by the elevated helper", RestoreUserStoreOverride ?? new RegistryRestoreStore(),
                _logging, CancellationToken.None));

        CleanupRestoreMessage? machineResult = null;
        if (machineKeys.Count > 0)
        {
            // Names only: the helper reads the values from the protected copy of the machine keys, never from this app.
            machineResult = await RunRestoreJobAsync(
                CleanupRestoreWorker.RegistryJobKind,
                new CleanupRestoreRegistryJob { BackupName = backupName, KeyPaths = machineKeys.Select(k => k.KeyPath).ToList() });
            if (machineResult is null && userKeys.Count == 0)
                return Loc["CleanupTargetFailed"];
        }

        var result = CleanupRestoreApply.Combine(userResult, machineResult);
        if (machineKeys.Count > 0 && machineResult is null)
            result.Failed += machineKeys.Count;

        _logging.Info($"Cleanup restore: {result.Restored} restored, {result.AlreadyPresent} present, {result.Refused} refused, {result.Failed} failed.");
        var line = string.Format(Loc["CleanupRestoreDone"], result.Restored, result.AlreadyPresent + plan.AlreadyPresent);
        return (result.Refused + result.Failed > 0
            ? $"{line} {string.Format(Loc["CleanupRestoreNotDone"], result.Refused + result.Failed)}"
            : line) + unavailable;
    }

    private async Task<string> RestoreDriversAsync(string folderName)
    {
        if (!CleanupRestoreService.DriverBackupExists(folderName))
            return Loc["CleanupRestoreBackupMissing"];

        var headline = string.Format(Loc["CleanupRestoreConfirmHeadline"], DriverPackageCount(folderName));
        var body = Loc["CleanupRestoreConfirmBody"];
        var confirmed = ConfirmRestoreOverride?.Invoke(headline, body)
            ?? Dialogs.Confirm(headline, body, Loc["CleanupRestoreFromHistory"]);
        if (!confirmed)
            return string.Empty;

        var result = await RunRestoreJobAsync(
            CleanupRestoreWorker.DriversJobKind, new CleanupRestoreDriversJob { FolderName = folderName });
        if (result is null)
            return Loc["CleanupTargetFailed"];

        _logging.Info($"Cleanup restore (drivers): {result.Restored} installed, {result.Refused} refused, {result.Failed} failed.");
        var line = string.Format(Loc["CleanupRestoreDone"], result.Restored, result.AlreadyPresent);
        return result.Refused + result.Failed > 0
            ? $"{line} {string.Format(Loc["CleanupRestoreNotDone"], result.Refused + result.Failed)}"
            : line;
    }

    /// <summary>How many driver packages the backup folder holds, read by the app (read-only) for the question.</summary>
    private static int DriverPackageCount(string folderName)
    {
        try
        {
            var folder = DriverBackupStaging.ResolveExistingPath(folderName);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, MaxRecursionDepth = 6,
            };
            return Math.Max(1, Directory.EnumerateFiles(folder, "*.inf", options).Take(CleanupRestoreWorker.MaxDriverPackages).Count());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 1;
        }
    }

    /// <summary>Each entry the question lists (the first ten) with its hive and uninstall command, the count of
    /// machine entries, then the one sentence about what stays.</summary>
    private string ConfirmationBody(CleanupRestorePlan plan)
    {
        const int Shown = 10;
        var sb = new StringBuilder();
        foreach (var entry in plan.Details.Take(Shown))
        {
            var hive = Loc[entry.Machine ? "CleanupRestoreHiveMachine" : "CleanupRestoreHiveUser"];
            sb.Append(entry.UninstallCommand is { } command
                ? string.Format(Loc["CleanupRestoreEntryCommand"], entry.Name, hive, command)
                : $"{entry.Name} ({hive})").Append('\n');
        }

        if (plan.Details.Count > Shown)
            sb.Append("...").Append('\n');

        if (sb.Length > 0)
            sb.Append('\n');

        if (plan.MachineEntryCount > 0)
            sb.Append(string.Format(Loc["CleanupRestoreMachineCount"], plan.MachineEntryCount)).Append("\n\n");

        return sb.Append(Loc["CleanupRestoreConfirmBody"]).ToString();
    }

    private async Task<CleanupRestoreMessage?> RunRestoreJobAsync(string kind, object payload)
    {
        if (RunRestoreJobOverride is { } fake)
            return await fake(kind, payload, CancellationToken.None);

        if (_elevated is null)
            return null;

        CleanupRestoreMessage? result = null;
        var ran = await _elevated.RunAsync(
            kind, payload, line =>
            {
                CleanupRestoreMessage? message = null;
                try
                {
                    message = JsonSerializer.Deserialize<CleanupRestoreMessage>(line, WorkerJson);
                }
                catch (JsonException)
                {
                    // a malformed worker line is ignored, never fatal
                }

                switch (message?.Type)
                {
                    case "done":
                        return false;
                    case "log":
                        _logging.Info($"cleanup worker: {message.Text}");
                        break;
                    case "result":
                        result = message;
                        break;
                }

                return true;
            },
            CancellationToken.None, exclusive: true);

        return ran ? result : null;
    }
}
