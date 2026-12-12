using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// The elevated half of a cleanup run: targets handed to the admin worker, its restore point and job kinds.
public partial class CleanupViewModel
{
    /// <summary>One target through the elevated helper. Returns null when the session broke, so the caller can fall back to a local pass.</summary>
    private async Task<CleanupOutcome?> CleanElevatedAsync(
        CleanupItemViewModel item, IProgress<CleanupProgress> progress, CancellationToken cancellationToken)
    {
        // Once "result" arrives for this target, later "progress" messages are ignored: progress callbacks run on pool threads, so a late one could move a finished figure back. ApplySingleTargetMessage carries the rule and is directly testable.
        var state = SingleTargetCleanupState.Initial;

        // Kept for as long as this target runs, so Pause and Stop can reach the elevated half of it.
        var handle = new ElevatedJobHandle();
        _cleanJobs.Add(handle);

        // A run that was already held before this target started has to hold this one too.
        if (IsPaused)
            _ = handle.PauseAsync();

        try
        {
            var completed = await RunElevatedAsync(
                "clean",
                [item],
                message =>
                {
                    var (nextState, progressToApply) = ApplySingleTargetMessage(state, message);
                    state = nextState;

                    if (progressToApply is { } applied)
                        progress.Report(applied);
                },
                cancellationToken,
                handle);

            return completed ? state.Outcome : null;
        }
        finally
        {
            // Out of the list as soon as this target is done, so a later Pause does not talk to a finished job.
            _cleanJobs.Remove(handle);
        }
    }

    private static bool IsSkipKeyShape(string? key) =>
        key is { Length: > 7 and < 80 } && key.StartsWith("Cleanup", StringComparison.Ordinal) && key.All(char.IsAsciiLetterOrDigit);

    /// <summary>One target's small state machine: "progress" updates the ring until "result" arrives, after which further "progress" is dropped. The handler serves one target at a time, so a plain sequence of calls reproduces the race without an elevated worker.</summary>
    internal static (SingleTargetCleanupState State, CleanupProgress? ProgressToApply) ApplySingleTargetMessage(
        SingleTargetCleanupState state, CleanupWorkerMessage message)
    {
        if (message.Type == "result")
        {
            var outcome = new CleanupOutcome(
                message.Freed, message.Files, message.Skipped, message.SkippedBytes,
                WasStopped: message.Stopped, DriverBackupFolderName: message.DriverBackupFolderName, RegistryBackupFileName: message.RegistryBackupFileName,
                TimedOut: message.TimedOut, ProtectedFiles: message.ProtectedFiles, ProtectedBytes: message.ProtectedBytes,
                RepairResult: message.RepairResult, Failed: message.Failed, ExitCode: message.ExitCode,
                QuarantinedBytes: message.QuarantinedBytes,
                // The reason text key is only looked up in this app's own strings, so a key from the pipe must look like one.
                SkipKey: IsSkipKeyShape(message.SkipKey) ? message.SkipKey : null,
                // A name from the pipe is only kept in the shape this app gives its folders; the restore resolves it again.
                QuarantineMachineFolder: Services.Uninstall.QuarantineStore.IsFolderName(message.QuarantineFolder) ? message.QuarantineFolder : null);
            return (state with { Finished = true, Outcome = outcome }, null);
        }

        if (message.Type == "progress" && !state.Finished)
            return (state, new CleanupProgress(message.Current ?? string.Empty, message.Percent, message.Freed));

        return (state, null);
    }

    internal readonly record struct SingleTargetCleanupState(bool Finished, CleanupOutcome? Outcome)
    {
        public static readonly SingleTargetCleanupState Initial = new(false, null);
    }

    /// <summary>The picks of the leftover programs row that lie in a machine-wide place (Program Files, ProgramData): the elevated worker's, never moved by the unelevated pass.</summary>
    internal static List<string> MachineLeftoverPaths(IEnumerable<string> picks)
    {
        var roots = Services.Uninstall.LeftoverRoots.Current();
        return [.. picks.Where(path => Services.Uninstall.LeftoverRoots.Full(path) is { } full
            && roots.LaneOfFolder(full) == Services.Uninstall.LeftoverLane.Machine)];
    }

    /// <summary>
    /// Adds the machine-lane picks of the leftover programs row to the unelevated pass's outcome: they go to the
    /// elevated worker (job kind "cleanup-leftovers-quarantine", paths only, the worker judges them again). A helper
    /// that is refused or dropped leaves them where they are and counts them as skipped.
    /// </summary>
    private async Task<CleanupOutcome> WithMachineLeftoversAsync(
        CleanupItemViewModel item, IReadOnlyList<string> picks, Task<CleanupOutcome> unelevatedPass,
        CancellationToken cancellationToken)
    {
        var user = await unelevatedPass;
        var machineCount = MachineLeftoverPaths(picks).Count;
        if (machineCount == 0 || user.WasStopped)
            return user;

        var state = SingleTargetCleanupState.Initial;
        var completed = await RunElevatedAsync(
            CleanupWorker.LeftoverQuarantineCommand, [item],
            message => state = ApplySingleTargetMessage(state, message).State,
            cancellationToken);

        var machine = completed && state.Outcome is { } reported
            ? MachineLeftoverOutcome(reported, machineCount)
            : new CleanupOutcome(0, 0, machineCount);
        return CombineLeftoverOutcomes(user, machine);
    }

    /// <summary>
    /// The two lanes' figures added up. A lane that was stopped or failed makes the whole row so: the row must not read Done
    /// while part of it never ran.
    /// </summary>
    internal static CleanupOutcome CombineLeftoverOutcomes(CleanupOutcome user, CleanupOutcome machine) => new(
        user.FreedBytes + machine.FreedBytes,
        user.DeletedFiles + machine.DeletedFiles,
        user.SkippedFiles + machine.SkippedFiles,
        user.SkippedBytes + machine.SkippedBytes,
        WasStopped: user.WasStopped || machine.WasStopped,
        Failed: user.Failed || machine.Failed,
        QuarantinedBytes: user.QuarantinedBytes + machine.QuarantinedBytes,
        QuarantineUserFolder: user.QuarantineUserFolder,
        QuarantineMachineFolder: machine.QuarantineMachineFolder);

    /// <summary>
    /// The machine lane's reply as figures. A reply flagged failed still carries what moved before the failure
    /// (those folders sit in the quarantine): they are credited, and the rest of the picks count as skipped.
    /// </summary>
    internal static CleanupOutcome MachineLeftoverOutcome(CleanupOutcome reported, int machineCount)
    {
        if (!reported.Failed)
            return reported;

        var moved = Math.Clamp(reported.DeletedFiles, 0, machineCount);
        return new CleanupOutcome(
            0, moved, machineCount - moved, WasStopped: reported.WasStopped, QuarantinedBytes: moved == 0 ? 0 : reported.QuarantinedBytes,
            QuarantineMachineFolder: moved == 0 ? null : reported.QuarantineMachineFolder);
    }

    /// <summary>One command to the shared elevated helper, replies decoded into cleanup messages. The helper belongs to the app, never shut down from here.</summary>
    private async Task<bool> RunElevatedAsync(
        string command,
        IReadOnlyList<CleanupItemViewModel> targets,
        Action<CleanupWorkerMessage> onMessage,
        CancellationToken cancellationToken,
        ElevatedJobHandle? handle = null,
        bool forceRestorePoint = false,
        bool allowStart = true,
        bool backgroundPriority = false)
    {
        if (_elevated is null)
            return false;

        var payload = new CleanupCommand
        {
            Command = command,
            TargetIds = targets.Select(i => i.Target.Id).ToList(),
            Language = LocalizationService.Instance.CurrentLanguage,
            CreateRestorePoint = forceRestorePoint,
            BackgroundPriority = command == "scan" && backgroundPriority,
            RegistryBackupFolder = _settings.Current.RegistryCleanup.BackupFolder,
            RegistryBackupRetentionCount = _settings.Current.RegistryCleanup.RetentionCount,
            // A "clean" command targets one item at a time; a scan needs no selection.
            SelectedLeftoverPaths = command == "clean" && targets is [{ Target.Kind: CleanupKind.LeftoverInstalls } only]
                ? SelectionFor(only).LeftoverPaths.ToList()
                : command == CleanupWorker.LeftoverQuarantineCommand && targets is [{ Target.Kind: CleanupKind.LeftoverInstalls } machineOnly]
                    ? MachineLeftoverPaths(SelectionFor(machineOnly).LeftoverPaths)
                    : [],
            RegistryFindings = command == "clean" && targets is [{ Target.Kind: CleanupKind.RegistryCleanup } onlyRegistry]
                ? SelectionFor(onlyRegistry).RegistryFindings.Select(f => new RegistryFindingDto
                {
                    Category = f.Category,
                    KeyPath = f.KeyPath,
                    ValueName = f.ValueName,
                    DisplayName = f.DisplayName,
                    BrokenTarget = f.BrokenTarget,
                }).ToList()
                : [],
            // Not kind-restricted: a detail list can exist on a Directories, AppCacheSweep or RegistryCleanup row, so a single-item "clean" carries that row's deselections.
            ExcludedEntryPaths = command == "clean" && targets is [{ } onlyItem]
                ? SelectionFor(onlyItem).ExcludedPaths.ToList()
                : [],
            RetryInUseOnce = command == "clean",
            SkipUpdateCleanup = command == "clean" && _runItems is { } runItems
                && DiskCleanupSkipsUpdateCleanup(runItems.Where(i => LaneFor(i.Target.Kind) == CleanupLane.Repair)),
            ConfirmedEntryPaths = command == "clean" && targets is [{ Target.Kind: CleanupKind.RecycleBin } onlyBin]
                ? SelectionFor(onlyBin).ConfirmedEntryPaths?.ToList()
                : null,
            SelectedDriverDeviceInstanceIds = command == "clean" && targets is [{ Target.Kind: CleanupKind.DriverCleanup } onlyDriver]
                ? SelectionFor(onlyDriver).DriverDeviceInstanceIds.ToList()
                : [],
            SelectedDriverPackageNames = command == "clean" && targets is [{ Target.Kind: CleanupKind.DriverCleanup } onlyDriverPkg]
                ? SelectionFor(onlyDriverPkg).DriverPackageNames.ToList()
                : [],
            SelectedPythonVersionPaths = command == "clean" && targets is [{ Target.Kind: CleanupKind.OldPythonVersions } onlyPython]
                ? SelectionFor(onlyPython).PythonVersionPaths.ToList()
                : [],
            CallerTempPaths = CleanupCatalog.OwnTempPaths().ToList(),
            MinFileAgeHours = _settings.Current.CleanupMinFileAgeHours.Count == 0
                ? null
                : new Dictionary<string, int>(_settings.Current.CleanupMinFileAgeHours, StringComparer.Ordinal),
            CallerProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            CallerProtectedFolders = CleanupSafety.ResolveOwnFolders().Protected.ToList(),
            CallerUserDataFolders = CleanupSafety.ResolveOwnFolders().UserData.ToList(),
            CallerSid = RecycleBinScanner.TryGetOwnSid(),
            CallerPythonOnPath = targets.Any(t => t.Target.Kind == CleanupKind.OldPythonVersions)
                ? new[] { "python", "pip" }.Select(ProcessRunner.Resolve).OfType<string>().ToList()
                : [],
        };

        // "cleanup" for a scan and for file-deletion "clean"; "cleanup-repair", "cleanup-diskcleanup", "cleanup-defrag" and "cleanup-registry" only for a single-target "clean" of that kind, so each gets its own lane in the elevated worker.
        var jobKind = command == CleanupWorker.LeftoverQuarantineCommand
            ? CleanupWorker.LeftoverQuarantineKind
            : command == "clean" && targets is [{ } onlyTarget]
                ? ElevatedJobKindFor(onlyTarget.Target.Kind)
                : "cleanup";

        return await _elevated.RunAsync(jobKind, payload, line =>
        {
            CleanupWorkerMessage? message;
            try
            {
                message = System.Text.Json.JsonSerializer.Deserialize<CleanupWorkerMessage>(
                    line, WorkerJson);
            }
            catch (System.Text.Json.JsonException)
            {
                return true;    // a malformed line is ignored, never fatal
            }

            if (message is null)
                return true;

            if (message.Type == "done")
                return false;

            if (message.Type == "log")
            {
                _logging.Info($"cleanup worker: {message.Text}");
                return true;
            }

            if (message.Type == "restorePointCreated")
            {
                RestorePointThrottle.TryWriteCreated(_logging, message.RestorePointCreatedAt ?? DateTimeOffset.UtcNow);
                return true;
            }

            // Onto the UI thread, synchronously: the "result" message assigns the outcome the caller reads after RunAsync returns. The UI thread awaits a TCS, so Invoke cannot deadlock.
            if (_dispatcher.CheckAccess())
                onMessage(message);
            else
                _dispatcher.Invoke(() => onMessage(message));

            return true;
        },
        cancellationToken,
        // Measuring only reads, so "scan" and "analyze" run alongside other work; treating them as exclusive would queue silently behind a cleanup and look like a hang. Cleaning takes the exclusive slot.
        exclusive: command is not ("scan" or "analyze"),
        handle,
        // An unattended run never raises UAC on its own: only the policy PromptAllowed may start the helper.
        allowStart && AllowHelperStart,
        summary: new ElevationSummary(0, 0, targets.Count, 0));
    }

    /// <summary>Whether this run as a whole warrants a restore point, checked once before any lane starts against the 24-hour throttle shared with the install page's toggle.</summary>
    private bool NeedsRestorePointForRun(IReadOnlyList<CleanupItemViewModel> selected, bool elevationRefused)
    {
        // Only a row with something to change asks: otherwise a no-op run would use up the 24-hour allowance, maybe with a UAC prompt and a minute's wait.
        var wantsRestorePoint = _settings.Current.Install.CreateRestorePoint
            && selected.Any(i => i.Target.Kind switch
            {
                CleanupKind.SystemRepair => true,
                CleanupKind.RegistryCleanup => SelectionFor(i).RegistryFindings.Count > 0,
                CleanupKind.DriverCleanup => SelectionFor(i).DriverDeviceInstanceIds.Count > 0
                    || SelectionFor(i).DriverPackageNames.Count > 0,
                CleanupKind.OldPythonVersions => SelectionFor(i).PythonVersionPaths.Count > 0,
                CleanupKind.OldDotnetVersions => SelectionFor(i).ConfirmedEntryPaths is { Count: > 0 },
                _ => false,
            });
        // A restore point needs administrator rights; asking again would raise the UAC prompt the user just declined.
        if (wantsRestorePoint && elevationRefused)
        {
            _logging.Info("Restore point skipped: administrator rights were declined for this run.");
            return false;
        }

        var shouldCreate = wantsRestorePoint
            && RestorePointThrottle.ShouldCreate(RestorePointThrottle.TryReadLastCreated(_logging), DateTimeOffset.UtcNow);
        if (wantsRestorePoint && !shouldCreate)
            _logging.Info("Restore point skipped: one was already created within the last 24 hours.");

        return shouldCreate;
    }

    /// <summary>Test seam: replaces the real elevated call with a fake awaitable.</summary>
    internal Func<CancellationToken, Task<bool>>? CreateRestorePointOverride { get; set; }

    /// <summary>Its own tiny elevated job (an empty "clean" command with <see cref="CleanupCommand.CreateRestorePoint"/> forced true), so it runs beside every lane. It uses the plain "cleanup" job kind, the same lane the file targets use, which gives the ordering the file lane needs.</summary>
    private Task<bool> CreateRestorePointAsync(CancellationToken cancellationToken) =>
        CreateRestorePointOverride?.Invoke(cancellationToken)
        ?? RunElevatedAsync("clean", [], _ => { }, cancellationToken, forceRestorePoint: true);

    private static readonly System.Text.Json.JsonSerializerOptions WorkerJson =
        new() { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

    /// <summary>The elevated job kind a single "clean" target's kind maps to; pure so it is directly testable. Repair, DiskCleanup, Defragmentation and RegistryCleanup get their own lane; every other kind shares "cleanup", which lets file targets run together. Registry cleanup has its own kind so it neither serialises against the file lane nor blocks installs in <see cref="ElevatedWorker"/>.</summary>
    internal static string ElevatedJobKindFor(CleanupKind kind) => kind switch
    {
        // The restore points join the repair job kind so they never run beside DISM or sfc; their lane in the dialog is the registry
        // one, which waits for this run's own restore point so that one is the newest and stays.
        CleanupKind.SystemRepair or CleanupKind.RestorePoints => "cleanup-repair",
        // The machine-lane picks of the leftover programs row (Program Files, ProgramData) move into the machine quarantine on their own job kind.
        CleanupKind.LeftoverInstalls => CleanupWorker.LeftoverQuarantineKind,
        // A custom task never goes through this shared helper: it has its own host and payload (CustomTaskElevatedRunner).
        CleanupKind.CustomTask => throw new InvalidOperationException("A custom task runs through CustomTaskElevatedRunner, not the shared cleanup helper."),
        CleanupKind.DiskCleanup => "cleanup-diskcleanup",
        CleanupKind.Defragmentation => "cleanup-defrag",
        CleanupKind.RegistryCleanup or CleanupKind.DriverCleanup or CleanupKind.OldPythonVersions => "cleanup-registry",
        _ => "cleanup",
    };
}
