using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The elevated half of the driver cleanup category: re-runs <see cref="DriverCleanupDiscovery"/> against a
/// FRESH inventory and acts only on rows that still match, never on the names the unelevated app sent over
/// the pipe. Every package name is re-validated against <see
/// cref="DriverCleanupDiscovery.IsOemPackageName"/> immediately before it reaches pnputil, and every
/// instance id must still be a live member of a freshly discovered "disconnected devices" row: nothing
/// arriving over the pipe is ever passed to pnputil unchecked. pnputil always runs by its absolute
/// <c>%windir%\System32</c> path, never resolved from PATH, and never with <c>/force</c>: a package
/// genuinely still in use is reported as skipped, not forced out. This class runs AS ADMIN and must never
/// resolve <see cref="AppPaths"/> or take an export destination from its caller: both would trust a path the
/// unelevated user controls. Exports go into its own ACL-protected staging root under ProgramData instead
/// (<see cref="DriverBackupStaging"/>); the unelevated caller copies that folder into the data folder
/// afterwards, best effort.
/// </summary>
public static class DriverCleanupExecutor
{
    public static async Task<CleanupOutcome> CleanAsync(
        IDriverInventoryProvider inventoryProvider,
        IReadOnlyCollection<string> selectedDeviceInstanceIds,
        IReadOnlyCollection<string> selectedPackageNames,
        LoggingService logging,
        CancellationToken cancellationToken)
    {
        var pnputil = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");
        if (!File.Exists(pnputil))
        {
            logging.Error("Driver cleanup: pnputil.exe was not found; nothing was removed.");
            return new CleanupOutcome(0, 0, selectedDeviceInstanceIds.Count + selectedPackageNames.Count);
        }

        var devices = inventoryProvider.GatherDevices(cancellationToken);
        // Only what this run acts on is size-walked: the selected packages and the packages the selected
        // devices are bound to (their size is what a removal frees). The listing itself stays complete.
        var packageNamesToMeasure = new HashSet<string>(selectedPackageNames, StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices)
        {
            if (selectedDeviceInstanceIds.Contains(device.InstanceId, StringComparer.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(device.InfPath))
            {
                packageNamesToMeasure.Add(Path.GetFileName(device.InfPath));
            }
        }

        var packages = inventoryProvider.GatherPackages(cancellationToken, packageNamesToMeasure.Contains);

        var devicesToRemove = DriverCleanupDiscovery.DiscoverDisconnectedDevices(devices, packages)
            .Where(c => selectedDeviceInstanceIds.Contains(c.InstanceId, StringComparer.OrdinalIgnoreCase))
            .ToList();
        var packagesToDelete = DriverCleanupDiscovery.DiscoverOldPackages(devices, packages)
            .Where(c => selectedPackageNames.Contains(c.PackageName, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (devicesToRemove.Count == 0 && packagesToDelete.Count == 0)
            return new CleanupOutcome(0, 0, 0);

        // Held open to the end of the job: the folder cannot be renamed or replaced meanwhile.
        using var staging = DriverBackupStaging.PrepareStagingRoot(logging);
        if (staging is null)
        {
            // Fail closed: with nowhere safe to export a package first, nothing is removed. Every row is
            // reported as skipped rather than silently deleting without the backup the consequence text
            // promises.
            logging.Error("Driver cleanup: no safe backup staging folder; nothing was removed.");
            return new CleanupOutcome(0, 0, devicesToRemove.Count + packagesToDelete.Count);
        }

        var folderName = staging.FolderName;
        var exported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? BackupFolderOrNull() => exported.Count > 0 ? folderName : null;
        try
        {
            var boundDevices = devices.ToList();
            // Several disconnected devices often share one oemNN.inf: it is backed up once, not once per device
            // (a GPU package can be a gigabyte), and a package the device loop already removed is not exported
            // again, and miscounted as "could not back up", when it is also selected as superseded.
            var deletedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deleted = 0;
            var skipped = 0;
            // Only a package that really left the driver store frees space, and a package several devices shared
            // counts once, when it goes.
            long freed = 0;

            foreach (var device in devicesToRemove)
            {
                // Returned, not thrown: the worker discards a cancelled call's outcome, and devices already
                // removed plus the backup made for them are real work the user must be told about.
                if (cancellationToken.IsCancellationRequested)
                    return new CleanupOutcome(freed, deleted, skipped, WasStopped: true, DriverBackupFolderName: BackupFolderOrNull());

                if (!DriverCleanupDiscovery.IsOemPackageName(device.PackageName))
                {
                    logging.Warn($"Driver cleanup: '{device.PackageName}' does not look like a driver package name; skipping '{device.InstanceId}'.");
                    skipped++;
                    continue;
                }

                if (!exported.Contains(device.PackageName)
                    && !await ExportPackageAsync(pnputil, device.PackageName, staging, logging, CancellationToken.None, device.SizeBytes))
                {
                    skipped++;
                    continue;
                }

                exported.Add(device.PackageName);

                var removed = await RunPnputilAsync(pnputil, ["/remove-device", device.InstanceId], logging, CancellationToken.None, killOnTimeout: false);
                if (!removed)
                {
                    skipped++;
                    continue;
                }

                deleted++;
                boundDevices.RemoveAll(d => string.Equals(d.InstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase));

                // The device's own package may now be unused (no other device still bound to it); a package
                // that still is stays exactly where it is, pnputil's own in-use check refuses it below and
                // that refusal is counted as skipped, never as a failure of this step. The bindings come from
                // the inventory taken once above, minus the devices removed since: a device that bound to the
                // package meanwhile is still caught by that same in-use check, so enumerating every device
                // again after each removal would buy nothing.
                var stillBound = boundDevices
                    .Any(d => !string.IsNullOrEmpty(d.InfPath)
                        && string.Equals(Path.GetFileName(d.InfPath), device.PackageName, StringComparison.OrdinalIgnoreCase));

                if (!stillBound && await RunPnputilAsync(pnputil, ["/delete-driver", device.PackageName], logging, CancellationToken.None, killOnTimeout: false)
                    && deletedPackages.Add(device.PackageName))
                {
                    freed += device.SizeBytes;
                }
            }

            foreach (var package in packagesToDelete)
            {
                // Returned, not thrown: the worker discards a cancelled call's outcome, and devices already
                // removed plus the backup made for them are real work the user must be told about.
                if (cancellationToken.IsCancellationRequested)
                    return new CleanupOutcome(freed, deleted, skipped, WasStopped: true, DriverBackupFolderName: BackupFolderOrNull());

                if (!DriverCleanupDiscovery.IsOemPackageName(package.PackageName))
                {
                    logging.Warn($"Driver cleanup: '{package.PackageName}' does not look like a driver package name; skipping.");
                    skipped++;
                    continue;
                }

                if (deletedPackages.Contains(package.PackageName))
                {
                    // Already removed together with its last device above.
                    deleted++;
                    continue;
                }

                if (!exported.Contains(package.PackageName)
                    && !await ExportPackageAsync(pnputil, package.PackageName, staging, logging, CancellationToken.None, package.SizeBytes))
                {
                    skipped++;
                    continue;
                }

                exported.Add(package.PackageName);

                // No /force: a package a device still quietly depends on is reported by pnputil as skipped
                // rather than being torn out from under it.
                var removed = await RunPnputilAsync(pnputil, ["/delete-driver", package.PackageName], logging, CancellationToken.None, killOnTimeout: false);
                if (removed)
                {
                    deleted++;
                    freed += package.SizeBytes;
                }
                else
                {
                    skipped++;
                }
            }

            return new CleanupOutcome(freed, deleted, skipped, DriverBackupFolderName: BackupFolderOrNull());
        }
        finally
        {
            // Whatever way the run ends (also a throw): trim old backups only if this run made one, else drop the empty folder.
            staging.Finish(exported.Count > 0, logging);
        }
    }

    internal static async Task<bool> ExportPackageAsync(
        string pnputil, string packageName, DriverBackupStaging.StagingFolder staging, LoggingService logging,
        CancellationToken cancellationToken, long sizeBytes = 0)
    {
        // The staging root itself, with its explicit ACL, was already created (and verified free of any
        // reparse point) by DriverBackupStaging.PrepareStagingRoot before the first row was ever attempted;
        // re-creating it here would only risk quietly replacing that ACL with an inherited one. It is checked
        // again before EVERY export, though: a row whose destination fails verification is skipped, never
        // removed without its backup.
        if (!staging.IsStillSafe())
        {
            logging.Error($"Driver cleanup: the backup folder failed verification; '{packageName}' was not backed up and not removed.");
            return false;
        }

        // What is in the folder before this export: a failed export's own files are removed again, so they never
        // sit in the backup without a hash and never make a restore refuse the packages that were backed up fine.
        Dictionary<string, DriverBackupStaging.StagingFolder.EntryStamp> before;
        try
        {
            before = staging.Snapshot();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the snapshot a failed export's files could not be told apart again: no export, so no removal.
            logging.Error($"Driver cleanup: the backup folder could not be read; '{packageName}' was not backed up and not removed: {ex.Message}");
            return false;
        }

        // pnputil writes a package's files flat into the folder it is given, so each package gets a folder of its own:
        // same-named files of two packages (a catalog, a driver binary) must never write over each other.
        var packageFolder = staging.CreatePackageFolder(packageName, logging);
        if (packageFolder is null)
        {
            logging.Error($"Driver cleanup: no backup folder for '{packageName}'; it was not backed up and not removed.");
            staging.DiscardChangesSince(before, logging);
            return false;
        }

        var exported = await RunPnputilAsync(
            pnputil, ["/export-driver", packageName, packageFolder], logging, cancellationToken,
            failureMessage: $"Driver cleanup: could not back up '{packageName}'; it was not removed.",
            timeout: ExportTimeout(sizeBytes));
        if (!exported)
        {
            staging.DiscardChangesSince(before, logging);
            return false;
        }

        // The hashes of the INF and CAT files are kept next to the export: a later restore installs only what still
        // matches them. Without the list the backup could not be trusted, so the package is not removed.
        if (!DriverBackupHashes.Record(staging.BackupRoot, logging))
        {
            logging.Error($"Driver cleanup: could not record the backup of '{packageName}'; it was not removed.");
            staging.DiscardChangesSince(before, logging);
            return false;
        }

        return true;
    }

    private static readonly TimeSpan PnputilBaseTimeout = TimeSpan.FromMinutes(2);

    /// <summary>How long one export may run: two minutes plus one per started 200 MB of package, at most half an
    /// hour. A big GPU package on a slow disk takes far longer than a small one; a fixed limit would kill the
    /// copy and the row would be skipped for no reason. Ending an export at the limit is harmless: nothing is
    /// removed without its backup.</summary>
    internal static TimeSpan ExportTimeout(long sizeBytes)
    {
        const long Block = 200L * 1024 * 1024;
        var blocks = sizeBytes <= 0 ? 0 : (sizeBytes + Block - 1) / Block;
        var timeout = PnputilBaseTimeout + TimeSpan.FromMinutes(Math.Min(blocks, 30));
        return timeout > TimeSpan.FromMinutes(30) ? TimeSpan.FromMinutes(30) : timeout;
    }

    /// <summary>pnputil passes the setup API's two "done, restart pending" codes through (3010
    /// ERROR_SUCCESS_REBOOT_REQUIRED, 1641 ERROR_SUCCESS_REBOOT_INITIATED); the change itself happened, so a
    /// device removed that way must still get its now-unbound package deleted.</summary>
    internal static bool IsPnputilSuccess(int exitCode) => exitCode is 0 or 3010 or 1641;

    /// <summary>Test seam for the pnputil launch (<see cref="ProcessRunner.RunAsync"/> is static): returns the
    /// exit code for the given arguments. Per async flow, so parallel tests never see each other's.</summary>
    internal static readonly AsyncLocal<Func<IReadOnlyList<string>, Task<int>>?> PnputilForTest = new();

    /// <summary>One pnputil launch as the runner is asked to make it.</summary>
    internal readonly record struct PnputilCall(IReadOnlyList<string> Arguments, TimeSpan Timeout, bool KillOnTimeout);

    /// <summary>Test seam for the whole launch, with its limit and kill rule visible; wins over
    /// <see cref="PnputilForTest"/> when both are set. Per async flow.</summary>
    internal static readonly AsyncLocal<Func<PnputilCall, Task<ProcessResult>>?> PnputilCallForTest = new();

    internal static async Task<bool> RunPnputilAsync(
        string pnputil, IReadOnlyList<string> arguments, LoggingService logging, CancellationToken cancellationToken,
        string? failureMessage = null, TimeSpan? timeout = null, bool killOnTimeout = true) =>
        (await RunPnputilForCodeAsync(pnputil, arguments, logging, cancellationToken, failureMessage, timeout, killOnTimeout)) is { } code
        && IsPnputilSuccess(code);

    /// <summary>The pnputil exit code, or null when the tool could not be run at all. A failing code is logged
    /// here, so a caller that only needs the code adds no log line of its own.</summary>
    internal static async Task<int?> RunPnputilForCodeAsync(
        string pnputil, IReadOnlyList<string> arguments, LoggingService logging, CancellationToken cancellationToken,
        string? failureMessage = null, TimeSpan? timeout = null, bool killOnTimeout = true)
    {
        try
        {
            var limit = timeout ?? PnputilBaseTimeout;
            var result = PnputilCallForTest.Value is { } call
                ? await call(new PnputilCall(arguments, limit, killOnTimeout))
                : PnputilForTest.Value is { } fake
                    ? new ProcessResult(await fake(arguments), "", "")
                    : await ProcessRunner.RunAsync(pnputil, arguments, limit, cancellationToken, killOnTimeout: killOnTimeout);

            // A change that is not killed gives no answer at the limit: the row counts as not confirmed, never as
            // freed, and the still-running tool is not cut off half way through a driver-store change.
            if (result.TimedOut)
            {
                logging.Warn($"Driver cleanup: pnputil {string.Join(' ', arguments)} did not finish within {limit.TotalMinutes:0} min; "
                    + (killOnTimeout ? "it was stopped." : "it was left running and its result is not confirmed."));
                return result.ExitCode;
            }

            if (IsPnputilSuccess(result.ExitCode))
            {
                if (result.ExitCode != 0)
                    logging.Info($"Driver cleanup: pnputil {string.Join(' ', arguments)} succeeded; a restart is needed to finish it (exit code {result.ExitCode}).");

                return result.ExitCode;
            }

            logging.Warn(failureMessage ?? $"Driver cleanup: pnputil {string.Join(' ', arguments)} failed with exit code {result.ExitCode}.");
            return result.ExitCode;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logging.Warn($"Driver cleanup: pnputil call failed: {ex.Message}");
            return null;
        }
    }
}
