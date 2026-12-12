using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.Sources.Windows;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The cleanup half of the elevated worker (<see cref="ElevatedWorker"/>): measure these targets, clean
/// those targets. Shows no UI.
/// Why an elevated process is needed at all: sfc, the DISM sequence and Disk Cleanup's unattended profile
/// ALL need admin, and without it they were silently doing nothing: the cleanup looked like it ran and
/// freed almost nothing. Windows' own Temp and the update cache have the same problem.
/// This is a deliberate, narrow exception to the "the elevated worker writes NO files" rule: deleting files
/// IS this job. What keeps it safe is unchanged from the unelevated path: every path still goes through
/// <see cref="CleanupSafety"/>, reparse points are skipped rather than followed, the catalogue is
/// hard-coded, and an id arriving over the pipe can only SELECT from that catalogue, never add to it. It
/// still writes no log file: its lines go back over the pipe.
/// </summary>
public static class CleanupWorker
{
    /// <summary>
    /// How often the buffer is flushed purely on a clock, on top of the explicit drains around the restore
    /// point and each target below. Those explicit calls cover the boundary between steps; this covers the
    /// inside of one, a single slow target (a DISM repair pass) would otherwise sit on its own log lines
    /// for its entire duration.
    /// </summary>
    private static readonly TimeSpan LogFlushInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Measures or cleans the elevation-needing targets named in one command. The token and the gate come
    /// from the app's Stop and Pause buttons, over the same pipe as the command itself.
    /// <paramref name="serviceOverride"/> is a test seam: it lets a test observe what the worker hands the
    /// service without running a real cleanup; <paramref name="isTrustedDirectory"/> is the seam for the
    /// folder-trust question behind the registry backup folder.
    /// </summary>
    public static async Task RunCommandAsync(
        CleanupCommand? command, StreamWriter writer, string jobId, LoggingService logging,
        CancellationToken cancellationToken, PauseGate pause, CleanupService? serviceOverride = null,
        Func<string, bool>? isTrustedDirectory = null, string? workerSidOverride = null)
    {
        if (command is null || command.Command is not ("scan" or "clean" or "analyze" or "leftovers" or LeftoverQuarantineCommand))
        {
            Send(writer, jobId, new CleanupWorkerMessage { Type = "done" });
            return;
        }

        LocalizationService.Instance.Apply(command.Language);

        // Set for this command's async flow only (it unwinds when this method returns).
        CleanupSafety.CallerFoldersForRun.Value =
            CleanupSafety.CallerFolders.From(command.CallerProtectedFolders, command.CallerUserDataFolders);

        // The cleanup row for leftover program folders in Program Files or ProgramData: the ticked folders go into
        // the machine quarantine, judged again here, never trusted as sent.
        if (command.Command == LeftoverQuarantineCommand)
        {
            await RunLeftoverQuarantineCommandAsync(
                command, writer, jobId, logging, cancellationToken, workerSidOverride ?? RecycleBinScanner.TryGetOwnSid());
            return;
        }

        // Traces of a removed program in the machine-wide places: no catalogue target, its own safety gate.
        if (command.Command == "leftovers")
        {
            await RunLeftoversCommandAsync(command, writer, jobId, logging, cancellationToken, isTrustedDirectory);
            return;
        }

        // No target list, no registry backup settings, nothing to resolve against the catalogue: this
        // is a single read-only DISM call, answered and finished before the "scan"/"clean"
        // machinery below (which the rest of this method still is) ever runs.
        if (command.Command == "analyze")
        {
            var analysis = await new CleanupService(logging).AnalyzeComponentStoreAsync(cancellationToken);

            // This branch returns before the log timer below exists, so the lines the analysis logged go out here.
            DrainLog(writer, jobId);
            Send(writer, jobId, new CleanupWorkerMessage
            {
                Type = "componentStore",
                ComponentStoreActualSizeBytes = analysis.ActualSizeBytes,
                ComponentStoreSharedWithWindowsBytes = analysis.SharedWithWindowsBytes,
                ComponentStoreBackupsBytes = analysis.BackupsAndDisabledFeaturesBytes,
                ComponentStoreCleanupRecommended = analysis.CleanupRecommended,
                ComponentStoreTimedOut = analysis.TimedOut,
            });
            Send(writer, jobId, new CleanupWorkerMessage { Type = "done" });
            return;
        }

        // Runs for the rest of this method (disposed on every exit path): the explicit DrainLog calls
        // below still fire immediately at each step's own boundary, this only covers the time spent
        // INSIDE one.
        using var logFlushTimer = new System.Threading.Timer(
            _ => DrainLog(writer, jobId), null, LogFlushInterval, LogFlushInterval);

        var service = serviceOverride ?? new CleanupService(logging);
        service.CallerProfilePath = command.CallerProfilePath;
        var registrySettings = new Models.Settings.RegistryCleanupSettings
        {
            BackupFolder = ChooseRegistryBackupFolder(
                command.RegistryBackupFolder, Models.Settings.RegistryCleanupSettings.DefaultBackupFolder, logging,
                isTrustedDirectory ?? ElevatedPathTrust.IsTrustedDirectory),
            RetentionCount = command.RegistryBackupRetentionCount,
        };

        var targets = WithRunFlags(ResolveElevatedTargets(command, logging.Warn), command);
        var workerSid = workerSidOverride ?? RecycleBinScanner.TryGetOwnSid();
        service.PythonCaller = new PythonCallerView(
            command.CallerPythonOnPath ?? [], IsForeignUser(command.CallerSid, workerSid));

        // A restore point before installs already exists (InstallWorker), and a cleaning run that
        // touches the registry, repairs Windows' own files, or removes a driver gets one too: those are
        // the kinds of change here that are hardest to undo by hand. Best effort, same as the install
        // path: a failure here must never block the cleanup the user already confirmed through the red
        // warning. command.CreateRestorePoint is the app's own at-most-once-per-24-hours decision, made
        // per RUN: this worker only ever obeys the flag, exactly like InstallWorker obeys
        // job.CreateRestorePoint, and never reads the timestamp file itself or second-guesses the
        // decision against ITS OWN target list. A restore-point-only job carries no targets
        // at all, on purpose.
        if (command.Command == "clean" && command.CreateRestorePoint)
        {
            // Flushed before the step starts, not only after: a repair pass can run for minutes, and
            // its own lines would otherwise sit behind it until it finished.
            DrainLog(writer, jobId);

            try
            {
                if (RestorePointService.TryCreate("Ultimate Updater, before registry cleanup / system repair / driver cleanup", logging))
                {
                    // The app owns every file this program ever writes, this worker writes none, so the
                    // fact travels back as data rather than the worker deciding anything from it.
                    Send(writer, jobId, new CleanupWorkerMessage
                    {
                        Type = "restorePointCreated",
                        RestorePointCreatedAt = DateTimeOffset.UtcNow,
                    });
                }
            }
            catch (Exception ex)
            {
                logging.Warn($"Restore point could not be created, cleaning anyway: {ex.Message}");
            }

            DrainLog(writer, jobId);
        }

        foreach (var target in targets)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            // Flushed before this target starts, not only after it finishes below: an earlier target
            // can have run for a while, and its lines should not make a later target's own lines wait.
            DrainLog(writer, jobId);

            // The elevated process may be another account (over-the-shoulder elevation): its HKCU is then
            // not the signed-in user's, so a per-user registry target would read and write the wrong hive.
            if (UserHiveMismatchReason(target, command.CallerSid, workerSid) is { } mismatch)
            {
                logging.Warn(mismatch);
                if (command.Command == "scan")
                    Send(writer, jobId, ScanMessage(target.Id, new CleanupScanResult(0, 0, 0)));
                else
                    Send(writer, jobId, new CleanupWorkerMessage { Type = "result", Id = target.Id, Failed = true });
                DrainLog(writer, jobId);
                continue;
            }

            try
            {
                if (command.Command == "scan")
                    await ScanOneAsync(service, target, writer, jobId, command.BackgroundPriority, cancellationToken);
                else
                    await CleanOneAsync(
                        service, target, writer, jobId, cancellationToken, pause, registrySettings,
                        command.SelectedLeftoverPaths, command.RegistryFindings, command.ExcludedEntryPaths,
                        command.SelectedDriverDeviceInstanceIds, command.SelectedDriverPackageNames,
                        command.SelectedPythonVersionPaths, command.ConfirmedEntryPaths, command.RetryInUseOnce);
            }
            catch (OperationCanceledException)
            {
                logging.Info($"Cleanup worker stopped at '{target.Id}'.");
                break;
            }
            catch (Exception ex)
            {
                // One target failing must never take the session down: the app is waiting for a "done"
                // and would otherwise sit there for ever.
                logging.Error($"Cleanup worker failed for '{target.Id}'", ex);

                // A clean with no result looks like a dropped helper to the app, which would then redo the
                // target without administrator rights. A failed result says what really happened. A scan
                // needs nothing: the app marks a row with no scan message as not measured.
                if (command.Command == "clean")
                    Send(writer, jobId, new CleanupWorkerMessage { Type = "result", Id = target.Id, Failed = true });
            }

            DrainLog(writer, jobId);
        }

        ElevatedWorker.StopLogFlushTimer(logFlushTimer);
        DrainLog(writer, jobId);
        Send(writer, jobId, new CleanupWorkerMessage { Type = "done" });
    }

    /// <summary>Most ticked leftovers one command may carry; anything beyond is ignored.</summary>
    internal const int MaxSelectedLeftovers = 500;

    /// <summary>The elevated job kind that carries a <see cref="LeftoverQuarantineCommand"/>.</summary>
    internal const string LeftoverQuarantineKind = "cleanup-leftovers-quarantine";

    /// <summary>The command of the job kind "cleanup-leftovers-quarantine": the machine-lane picks of the leftover programs row.</summary>
    internal const string LeftoverQuarantineCommand = "leftovers-quarantine";

    /// <summary>
    /// Whether a cleanup job of <paramref name="kind"/> may carry <paramref name="command"/>. The kind picks the
    /// lane, the exclusivity and the contention group, so the caller must not be able to choose those
    /// separately from the work: the quarantine kind carries only the quarantine command (and that command only
    /// that kind), the per-lane kinds only "scan" or "clean", plain "cleanup" the rest.
    /// </summary>
    internal static bool CommandMatchesKind(string kind, string? command) => kind switch
    {
        LeftoverQuarantineKind => command == LeftoverQuarantineCommand,
        "cleanup" => command is "scan" or "clean" or "analyze" or "leftovers",
        "cleanup-repair" or "cleanup-diskcleanup" or "cleanup-defrag" or "cleanup-registry" => command is "scan" or "clean",
        _ => false,
    };

    /// <summary>The target id the "result" of a <see cref="LeftoverQuarantineCommand"/> carries (the catalogue row's id).</summary>
    internal const string LeftoverProgramsId = "leftover-programs";

    private static async Task RunLeftoverQuarantineCommandAsync(
        CleanupCommand command, StreamWriter writer, string jobId, LoggingService logging, CancellationToken cancellationToken,
        string? workerSid)
    {
        try
        {
            Send(writer, jobId, LeftoverQuarantineResult(
                command, workerSid, paths => CleanupLeftoverQuarantine.Move(paths, LeftoverLane.Machine, logging, cancellationToken),
                logging.Warn));
        }
        catch (OperationCanceledException)
        {
            logging.Info("Cleanup worker stopped during the leftover quarantine.");
        }
        catch (Exception ex)
        {
            logging.Error("Cleanup worker failed to quarantine leftovers", ex);
            Send(writer, jobId, new CleanupWorkerMessage { Type = "result", Id = LeftoverProgramsId, Failed = true });
        }

        DrainLog(writer, jobId);
        Send(writer, jobId, new CleanupWorkerMessage { Type = "done" });
    }

    /// <summary>
    /// The result of one <see cref="LeftoverQuarantineCommand"/>: at most <see cref="MaxSelectedLeftovers"/> paths go to
    /// <paramref name="move"/>, which judges every one again from this process's own view of the machine
    /// (<see cref="CleanupLeftoverQuarantine.Move"/>); nothing the pipe carries can name a folder the worker did not find itself.
    /// That judgment reads the evidence of the account this worker runs as (its HKCU uninstall keys, AppData,
    /// shortcuts), so when that is not the account that asked (over-the-shoulder elevation by another admin, or a
    /// SID missing on either side) the evidence is not the caller's: every pick then stays and counts as skipped.
    /// </summary>
    internal static CleanupWorkerMessage LeftoverQuarantineResult(
        CleanupCommand command, string? workerSid, Func<IReadOnlyCollection<string>, CleanupOutcome> move,
        Action<string>? logWarning = null)
    {
        var picks = command.SelectedLeftoverPaths.Take(MaxSelectedLeftovers).ToList();
        if (picks.Count > 0 && IsForeignUser(command.CallerSid, workerSid))
        {
            logWarning?.Invoke(
                "Cleanup leftovers: this helper runs as another account than the one that asked, so the programs it would judge by are not the caller's; nothing was moved.");
            return new CleanupWorkerMessage
            {
                Type = "result",
                Id = LeftoverProgramsId,
                Skipped = picks.Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            };
        }

        var outcome = move(picks);
        return new CleanupWorkerMessage
        {
            Type = "result",
            Id = LeftoverProgramsId,
            Freed = outcome.FreedBytes,
            QuarantinedBytes = outcome.QuarantinedBytes,
            QuarantineFolder = outcome.QuarantineMachineFolder,
            Files = outcome.DeletedFiles,
            Skipped = outcome.SkippedFiles,
            Stopped = outcome.WasStopped,
            Failed = outcome.Failed,
        };
    }

    private static async Task RunLeftoversCommandAsync(
        CleanupCommand command, StreamWriter writer, string jobId, LoggingService logging,
        CancellationToken cancellationToken, Func<string, bool>? isTrustedDirectory)
    {
        try
        {
            var roots = LeftoverRoots.Current();
            var registry = WindowsRegistryView.Instance;
            var remover = new LeftoverRemover(new LeftoverScanner(roots, registry), roots, logging);
            var backupFolder = ChooseRegistryBackupFolder(
                command.RegistryBackupFolder, Models.Settings.RegistryCleanupSettings.DefaultBackupFolder, logging,
                isTrustedDirectory ?? ElevatedPathTrust.IsTrustedDirectory);

            // Quarantine folders past their 14 days are pruned here, by the next elevated removal (no extra prompt).
            QuarantineStore.Prune(QuarantineStore.MachineRoot(), DateTime.Now, logging, requireProtectedAcl: true);

            using var quarantine = command.LeftoverSubject is { } subject && command.SelectedLeftovers.Count > 0
                ? QuarantineSession.OpenMachine(subject.Name, logging)
                : null;
            Send(writer, jobId, await LeftoversResultAsync(command, remover, registry, backupFolder, cancellationToken, quarantine, logging));
        }
        catch (OperationCanceledException)
        {
            logging.Info("Cleanup worker stopped during the leftover removal.");
        }
        catch (Exception ex)
        {
            logging.Error("Cleanup worker failed to remove leftovers", ex);
            Send(writer, jobId, new CleanupWorkerMessage { Type = "result", Id = LeftoversId, Failed = true });
        }

        DrainLog(writer, jobId);
        Send(writer, jobId, new CleanupWorkerMessage { Type = "done" });
    }

    /// <summary>True when <paramref name="key"/> names an Uninstall key whose parent still lists it.</summary>
    private static bool IsStillListed(IRegistryView registry, string key)
    {
        var split = key.LastIndexOf('\\');
        if (split <= 0 || split == key.Length - 1)
            return false;

        var parent = key[..split];
        var leaf = key[(split + 1)..];
        return registry.SubKeyNames(parent).Contains(leaf, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The id the "result" of a "leftovers" command carries.</summary>
    internal const string LeftoversId = "leftovers";

    /// <summary>
    /// The machine-lane removal of one "leftovers" command and its result message. Only the machine lane is
    /// ever handled here (Program Files, ProgramData, HKLM, all-users shortcuts); the user's own places are the
    /// app's to remove, and an elevated process may be another account. The ticked items are looked up again in
    /// a scan made here from this process's own view of the machine, so nothing the pipe carries can name a
    /// path or key the worker did not find itself.
    /// </summary>
    internal static async Task<CleanupWorkerMessage> LeftoversResultAsync(
        CleanupCommand command, LeftoverRemover remover, IRegistryView registry, string backupFolder,
        CancellationToken cancellationToken, QuarantineSession? quarantine = null, LoggingService? logging = null)
    {
        if (command.LeftoverSubject is not { } subject || command.SelectedLeftovers.Count == 0)
            return new CleanupWorkerMessage { Type = "result", Id = LeftoversId };

        // The subject comes over the pipe. A program the machine still lists is not a removed program, and
        // leaving its own entry out of the claims would let its install folder pass as a leftover.
        if (IsStillListed(registry, subject.Key))
        {
            logging?.Warn("Cleanup worker refused a leftover removal: the program's uninstall entry is still installed.");
            return new CleanupWorkerMessage { Type = "result", Id = LeftoversId };
        }

        var claims = LeftoverClaims.FromRegistry(registry)
            .WithText(command.LeftoverClaimedNames, command.LeftoverClaimedPublishers, command.LeftoverClaimedPaths);

        var removal = await remover.RemoveAsync(
            subject, claims, LeftoverLane.Machine, command.SelectedLeftovers.Take(MaxSelectedLeftovers).ToList(),
            backupFolder, command.RegistryBackupRetentionCount, cancellationToken, quarantine);

        return new CleanupWorkerMessage
        {
            Type = "result",
            Id = LeftoversId,
            QuarantineFolder = quarantine is { HasItems: true } ? quarantine.FolderName : null,
            Freed = removal.FreedBytes,
            FreedIsLowerBound = removal.FreedIsLowerBound,
            Files = removal.Removed,
            Skipped = removal.Skipped,
        };
    }

    /// <summary>
    /// Which catalogue targets a "scan"/"clean" command actually reaches: only an id that exists in OUR
    /// catalogue, and only one that actually needs elevation (an elevated process has no business doing
    /// work the app could have done itself). Iterating the CATALOGUE and testing membership in
    /// <paramref name="targetIds"/> (never the other way around) is what makes an unknown id, a path-shaped
    /// id, or a value repeated several times in the command all resolve to nothing extra: the catalogue has
    /// exactly one entry per real id, so nothing arriving over the pipe can ever add a target, widen one, or
    /// select the same one twice. Pulled out of <see cref="RunCommandAsync"/> so this guarantee is provable
    /// on its own, without a pipe, a job id or a running worker.
    /// </summary>
    internal static IReadOnlyList<CleanupTarget> ResolveElevatedTargets(IReadOnlyList<string> targetIds) =>
        ResolveElevatedTargets(targetIds, null, null, null);

    /// <summary>The command form: the catalogue is built with the caller's own Temp folders so the all-users
    /// Temp list leaves them out (see <see cref="CleanupCatalog.BuildFor"/>). <paramref name="usersRoot"/> is a
    /// test seam for the profiles folder.</summary>
    internal static IReadOnlyList<CleanupTarget> ResolveElevatedTargets(
        CleanupCommand command, Action<string>? logWarning = null, string? usersRoot = null) =>
        ResolveElevatedTargets(command.TargetIds, command.CallerTempPaths, logWarning, usersRoot, command.MinFileAgeHours);

    private static IReadOnlyList<CleanupTarget> ResolveElevatedTargets(
        IReadOnlyList<string> targetIds, IReadOnlyList<string>? callerTempPaths, Action<string>? logWarning,
        string? usersRoot, IReadOnlyDictionary<string, int>? minFileAgeHours = null) =>
        CleanupCatalog.BuildFor(logWarning, callerTempPaths, usersRoot, minFileAgeHours: minFileAgeHours)
            .Where(target => target.NeedsElevation && targetIds.Contains(target.Id, StringComparer.Ordinal))
            .ToList();

    /// <summary>Applies the run-wide flags of the command to the resolved targets. The flag only narrows a Disk Cleanup target (see <see cref="CleanupTarget.SkipsUpdateCleanup"/>).</summary>
    internal static IReadOnlyList<CleanupTarget> WithRunFlags(IReadOnlyList<CleanupTarget> targets, CleanupCommand command) =>
        !command.SkipUpdateCleanup
            ? targets
            : targets.Select(t => t.Kind == CleanupKind.DiskCleanup ? t with { SkipsUpdateCleanup = true } : t).ToList();

    /// <summary>Whether the target reads or writes a per-user registry hive (any root under HKCU).</summary>
    internal static bool TouchesCurrentUserHive(CleanupTarget target) =>
        target.Kind == CleanupKind.RegistryCleanup
        && target.RegistryCategories
            .SelectMany(RegistryCleanupScanner.RootKeys)
            .Any(root => root.StartsWith(@"HKCU\",StringComparison.OrdinalIgnoreCase));

    /// <summary>True unless both SIDs are known and equal (a missing SID fails closed, like the hive check).</summary>
    internal static bool IsForeignUser(string? callerSid, string? workerSid) =>
        string.IsNullOrWhiteSpace(callerSid) || string.IsNullOrWhiteSpace(workerSid)
        || !string.Equals(callerSid, workerSid, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Why a target must not run in this worker, or null when it may. A per-user registry target runs only
    /// when the worker's token user is the caller's user; a missing SID on either side counts as a
    /// mismatch (fail closed).
    /// </summary>
    internal static string? UserHiveMismatchReason(CleanupTarget target, string? callerSid, string? workerSid)
    {
        if (!TouchesCurrentUserHive(target))
            return null;

        if (!string.IsNullOrWhiteSpace(callerSid) && !string.IsNullOrWhiteSpace(workerSid)
            && string.Equals(callerSid, workerSid, StringComparison.OrdinalIgnoreCase))
            return null;

        return ForeignUserReason(target.Id);
    }

    /// <summary>The sentence for a per-user registry subject (a cleanup row id, a restored key) the elevated
    /// account may not touch because it is not the signed-in user.</summary>
    internal static string ForeignUserReason(string subject) =>
        $"Cleanup: '{subject}' skipped; the elevated account is not the signed-in user, so its per-user registry is not theirs.";

    private static async Task ScanOneAsync(
        CleanupService service, CleanupTarget target, StreamWriter writer, string jobId, bool background,
        CancellationToken cancellationToken)
    {
        var result = await service.ScanAsync(target, cancellationToken, 0, background);
        Send(writer, jobId, ScanMessage(target.Id, result));
    }

    /// <summary>
    /// The wire form of one target's scan result. The app reuses it for targets it scans itself, so the
    /// driver and Python candidates reach the rows the same way whichever process measured them.
    /// </summary>
    internal static CleanupWorkerMessage ScanMessage(string targetId, CleanupScanResult result) =>
        new()
        {
            Type = "scan",
            Id = targetId,
            Bytes = result.Bytes,
            Files = result.Files,
            Skipped = result.Skipped,
            SizeUnknown = result.SizeUnknown,
            LeftoverCandidates = result.Candidates?
                .Select(c => new LeftoverCandidateDto
                {
                    Path = c.Path,
                    DisplayName = c.DisplayName,
                    SizeBytes = c.SizeBytes,
                    LogicalBytes = c.LogicalBytes,
                    NewestWriteTime = c.NewestWriteTime,
                })
                .ToList(),
            RegistryFindings = result.RegistryFindings?
                .Select(f => new RegistryFindingDto
                {
                    Category = f.Category,
                    KeyPath = f.KeyPath,
                    ValueName = f.ValueName,
                    DisplayName = f.DisplayName,
                    BrokenTarget = f.BrokenTarget,
                })
                .ToList(),
            Entries = result.Entries?
                .Select(e => new CleanupEntryDto
                {
                    Path = e.Path,
                    DisplayName = e.DisplayName,
                    Bytes = e.Bytes,
                    Files = e.Files,
                    OldestWriteTime = e.OldestWriteTime,
                    NewestWriteTime = e.NewestWriteTime,
                    Type = e.Type,
                    OriginalPath = e.OriginalPath,
                })
                .ToList(),
            OmittedEntryCount = result.OmittedEntryCount,
            OmittedEntryBytes = result.OmittedEntryBytes,
            DriverDeviceCandidates = result.DriverDeviceCandidates?
                .Select(c => new DriverDeviceCandidateDto
                {
                    InstanceId = c.InstanceId,
                    DisplayName = c.DisplayName,
                    ClassName = c.ClassName,
                    PackageName = c.PackageName,
                    LastConnected = c.LastConnected,
                    LastConnectedKind = c.LastConnectedKind,
                    Provider = c.Provider,
                    OriginalName = c.OriginalName,
                    StorePath = c.StorePath,
                    Version = c.Version,
                    Date = c.Date,
                    SizeBytes = c.SizeBytes,
                    NewerVersion = c.NewerVersion,
                    NewerDate = c.NewerDate,
                })
                .ToList(),
            DriverPackageCandidates = result.DriverPackageCandidates?
                .Select(c => new DriverPackageCandidateDto
                {
                    PackageName = c.PackageName,
                    Provider = c.Provider,
                    ClassName = c.ClassName,
                    Version = c.Version,
                    Date = c.Date,
                    SizeBytes = c.SizeBytes,
                    OriginalName = c.OriginalName,
                    StorePath = c.StorePath,
                    NewerVersion = c.NewerVersion,
                    NewerDate = c.NewerDate,
                    IsSuperseded = c.IsSuperseded,
                })
                .ToList(),
            PythonVersionCandidates = result.PythonVersionCandidates?
                .Select(c => new PythonVersionCandidateDto
                {
                    PythonExe = c.PythonExe,
                    DisplayLabel = c.DisplayLabel,
                    SitePackages = c.SitePackages,
                    SizeBytes = c.SizeBytes,
                    PackageCount = c.PackageCount,
                    PerUser = c.PerUser,
                    VenvUseCount = c.VenvUseCount,
                })
                .ToList(),
        };

    private static async Task CleanOneAsync(
        CleanupService service, CleanupTarget target, StreamWriter writer, string jobId,
        CancellationToken cancellationToken, PauseGate pause, Models.Settings.RegistryCleanupSettings registrySettings,
        List<string> selectedLeftoverPaths, List<RegistryFindingDto> registryFindings,
        List<string> excludedEntryPaths, List<string> selectedDriverDeviceInstanceIds,
        List<string> selectedDriverPackageNames, List<string> selectedPythonVersionPaths,
        List<string>? confirmedEntryPaths, bool retryInUseOnce = false)
    {
        var progress = new Progress<CleanupProgress>(report => Send(writer, jobId, new CleanupWorkerMessage
        {
            Type = "progress",
            Id = target.Id,
            Percent = report.Percent,
            Freed = report.FreedBytes,
            Current = report.CurrentItem,
        }));

        var findings = registryFindings
            .Select(f => new RegistryFinding(f.Category, f.KeyPath, f.ValueName, f.DisplayName, f.BrokenTarget))
            .ToList();

        // Stopping IS honoured here; deleting files is safe to abandon at any point. The one thing that is
        // never killed mid-write is a repair step: CleanupService runs sfc and DISM with no token of their
        // own and checks between steps instead, because killing DISM can leave the component store
        // inconsistent. Stop is therefore instant everywhere except inside a running repair step.
        var outcome = await service.CleanAsync(
            target, progress, cancellationToken, pause, registrySettings, selectedLeftoverPaths, findings,
            excludedEntryPaths, selectedDriverDeviceInstanceIds: selectedDriverDeviceInstanceIds,
            selectedDriverPackageNames: selectedDriverPackageNames,
            selectedPythonVersionPaths: selectedPythonVersionPaths, confirmedEntryPaths: confirmedEntryPaths);

        // The files this pass found in use get one more try on this side, with the same checks; the list never leaves the worker. A worker pass is never a recycle-bin pass.
        if (retryInUseOnce)
            outcome = await service.RetryInUseOnceAsync(target, outcome, excludedEntryPaths, recycleInsteadOfDelete: false, cancellationToken, pause);

        Send(writer, jobId, new CleanupWorkerMessage
        {
            Type = "result",
            Id = target.Id,
            Freed = outcome.FreedBytes,
            Files = outcome.DeletedFiles,
            Skipped = outcome.SkippedFiles,
            SkippedBytes = outcome.SkippedBytes,
            ProtectedFiles = outcome.ProtectedFiles,
            ProtectedBytes = outcome.ProtectedBytes,
            Stopped = outcome.WasStopped,
            TimedOut = outcome.TimedOut,
            Failed = outcome.Failed,
            ExitCode = outcome.ExitCode,
            RepairResult = outcome.RepairResult,
            DriverBackupFolderName = outcome.DriverBackupFolderName,
            RegistryBackupFileName = outcome.RegistryBackupFileName,
        });
    }

    /// <summary>
    /// The folder the elevated registry backup may write to and prune. The payload comes from the unelevated
    /// side, and an admin write or delete steered into a folder only administrators can change would be a
    /// write primitive there. A payload folder is therefore used only when it is the worker's own default or
    /// sits where an ordinary user can write anyway (so an admin write there gains nothing): the nearest
    /// existing folder at or above it must exist, have a readable ACL and not be an admin-only location.
    /// Anything else is logged and replaced by <paramref name="workerDefault"/>.
    /// </summary>
    internal static string ChooseRegistryBackupFolder(
        string? requested, string workerDefault, LoggingService logging, Func<string, bool> isTrustedDirectory)
    {
        if (string.IsNullOrWhiteSpace(requested))
            return workerDefault;

        try
        {
            // A local, link-free folder inside this account's profile only: a share, a link or a spot outside
            // the profile is not somewhere the backup may be written to or pruned in, and the backup refuses
            // it later anyway. Rejected here it falls back to the default instead of failing the run.
            if (!CleanupSafety.IsLocalPathWithoutLinks(requested) || !RegistryBackupService.IsWithinUserProfile(requested))
                return RejectBackupFolder(requested, workerDefault, logging);

            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(requested));
            if (string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(workerDefault)),
                    StringComparison.OrdinalIgnoreCase))
                return workerDefault;

            var probe = full;
            while (probe is not null && !Directory.Exists(probe))
                probe = Path.GetDirectoryName(probe);

            if (probe is null)
                return RejectBackupFolder(requested, workerDefault, logging);

            // An unreadable ACL says nothing about who can write there: refused rather than guessed.
            _ = new DirectoryInfo(probe).GetAccessControl(System.Security.AccessControl.AccessControlSections.Access);

            return isTrustedDirectory(probe) ? RejectBackupFolder(requested, workerDefault, logging) : requested;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or System.Security.SecurityException
                                       or InvalidOperationException)
        {
            return RejectBackupFolder(requested, workerDefault, logging);
        }
    }

    private static string RejectBackupFolder(string requested, string workerDefault, LoggingService logging)
    {
        logging.Error($"Registry cleanup: the backup folder '{requested}' sent to the administrator worker is not accepted; using the default folder.");
        return workerDefault;
    }

    private static void DrainLog(StreamWriter writer, string jobId)
    {
        while (ElevatedWorker.TryDequeueLog(out var line))
            Send(writer, jobId, new CleanupWorkerMessage { Type = "log", Text = line });
    }

    /// <summary>Every reply goes through the worker's single write lock; jobs run concurrently.</summary>
    private static bool Send(StreamWriter writer, string jobId, CleanupWorkerMessage message) =>
        ElevatedWorker.Send(writer, jobId, message);
}
