using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Cleanup;

// The leftover programs row moves folders into the one 14-day quarantine the uninstaller uses. This file makes those
// moves reachable: the run leaves a line in the app's history (where "Restore leftovers" lives) and the cleanup's own
// history area offers the same restore.
public partial class CleanupViewModel
{
    /// <summary>The catalogue id of the leftover programs row (also the history area's id).</summary>
    internal const string LeftoverAreaId = "leftover-programs";

    /// <summary>Test seam: replaces the restore of the quarantine folders (user folder name, machine folder name).</summary>
    internal Func<string?, string?, Task<UninstallRestoreOutcome>>? RestoreQuarantineOverride { get; set; }

    /// <summary>Whether the area holds quarantine folders that can still be put back: the folder is there and inside its 14 days.</summary>
    internal static bool QuarantineAvailable(CleanupHistoryArea area) =>
        area.Id == LeftoverAreaId
        && (FolderRestorable(QuarantineStore.UserRoot(), area.QuarantineUser)
            || FolderRestorable(QuarantineStore.MachineRoot(), area.QuarantineMachine));

    /// <summary>True when the area names a quarantine folder at all (the folder may be gone by now).</summary>
    internal static bool HasQuarantineFolders(CleanupHistoryArea area) =>
        area.Id == LeftoverAreaId
        && (QuarantineStore.IsFolderName(area.QuarantineUser) || QuarantineStore.IsFolderName(area.QuarantineMachine));

    private static bool FolderRestorable(string root, string? name) =>
        QuarantineStore.IsFolderName(name)
        && QuarantineStore.IsRestorable(name, DateTime.Now)
        && QuarantineStore.ResolveFolder(root, name) is not null;

    /// <summary>The history line the app's own history window shows for a run's quarantined leftovers; null when nothing was quarantined.</summary>
    internal static HistoryEntry? QuarantineHistoryEntry(string name, string? userFolder, string? machineFolder)
    {
        var user = QuarantineStore.IsFolderName(userFolder) ? userFolder : null;
        var machine = QuarantineStore.IsFolderName(machineFolder) ? machineFolder : null;
        return user is null && machine is null
            ? null
            : new HistoryEntry
            {
                Timestamp = DateTimeOffset.Now,
                SourceId = "cleanup",
                ItemId = LeftoverAreaId,
                Name = name,
                Success = true,
                Action = "leftovers",
                QuarantineUser = user,
                QuarantineMachine = machine,
            };
    }

    /// <summary>Puts the run's quarantined leftover folders on the app's history, next to the uninstaller's, so one list restores both. Never throws: the run has already happened.</summary>
    private void RecordQuarantineInAppHistory(IEnumerable<CleanupItemViewModel> ran)
    {
        if (_appHistory is null)
            return;

        try
        {
            foreach (var item in ran.Where(i => i.Target.Kind == CleanupKind.LeftoverInstalls))
            {
                if (QuarantineHistoryEntry(Loc[item.Target.TitleKey], item.QuarantineUserFolder, item.QuarantineMachineFolder) is { } line)
                    _appHistory.Append(line);
            }
        }
        catch (Exception ex)
        {
            _logging.Warn($"The quarantined folders could not be recorded in the history: {ex.Message}");
        }
    }

    /// <summary>Restores the folders a leftover programs area moved into the quarantine, after one question, and answers the line the row shows.</summary>
    private async Task<string> RestoreQuarantinedAsync(CleanupHistoryArea area)
    {
        var headline = Loc["CleanupRestoreQuarantineHeadline"];
        var body = Loc["CleanupRestoreQuarantineBody"];
        var confirmed = ConfirmRestoreOverride?.Invoke(headline, body)
            ?? Dialogs.Confirm(headline, body, Loc["CleanupRestoreFromHistory"]);
        if (!confirmed)
            return string.Empty;

        // The history file is user-writable: a malformed half is dropped here rather than reported as a failed restore.
        var user = QuarantineStore.IsFolderName(area.QuarantineUser) ? area.QuarantineUser : null;
        var machine = QuarantineStore.IsFolderName(area.QuarantineMachine) ? area.QuarantineMachine : null;
        var outcome = await (RestoreQuarantineOverride?.Invoke(user, machine)
            ?? new UninstallRestoreService(_logging, _elevated).RestoreAsync(user, machine, CancellationToken.None));
        _logging.Info($"Cleanup restore (leftovers): {outcome.Result.Restored} restored, {outcome.Result.AlreadyPresent} present, {outcome.Result.Failed} failed.");
        return outcome.Describe();
    }
}
