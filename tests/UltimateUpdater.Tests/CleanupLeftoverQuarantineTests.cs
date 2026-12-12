using System.IO;
using UltimateUpdater.Models;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The leftover programs row moves its picks into the shared quarantine (never the recycle bin), after
/// a fresh discovery pass in the lane that runs the move.</summary>
[Trait("Layer", "Integration")]
public sealed class CleanupLeftoverQuarantineTests
{
    private static LeftoverCandidate Candidate(string path, long size = 4096) =>
        new(path, Path.GetFileName(path), size, DateTimeOffset.UtcNow.AddDays(-400));

    private static CleanupOutcome MoveUser(
        LeftoverTree tree, IReadOnlyCollection<string> picks, IReadOnlyList<LeftoverCandidate> offered, string quarantineRoot,
        out int prunes)
    {
        var pruned = 0;
        var outcome = CleanupLeftoverQuarantine.Move(
            picks, LeftoverLane.User, new LoggingService(), CancellationToken.None,
            () => offered, tree.Roots,
            () => QuarantineSession.OpenUser(CleanupLeftoverQuarantine.ProgramName, new LoggingService(), quarantineRoot),
            () => pruned++);
        prunes = pruned;
        return outcome;
    }

    [Fact]
    public async Task A_picked_user_folder_goes_into_a_quarantine_folder_and_can_be_restored()
    {
        using var tree = new LeftoverTree();
        var folder = tree.Folder("AppData", "Roaming", "OldTool");
        var root = QuarantineStore.UserRoot(tree.LocalAppData);

        var outcome = MoveUser(tree, [folder], [Candidate(folder)], root, out var prunes);

        // A same-drive move frees nothing on the drive: the bytes are quarantined, never freed.
        Assert.Equal(new CleanupOutcome(0, 1, 0, QuarantinedBytes: 4096), outcome with { QuarantineUserFolder = null });
        Assert.Equal(1, prunes);
        Assert.False(Directory.Exists(folder));
        var quarantine = Assert.Single(Directory.GetDirectories(root));
        // The outcome names the quarantine folder, so the run can be recorded and restored from history later.
        Assert.Equal(Path.GetFileName(quarantine), outcome.QuarantineUserFolder);
        Assert.Null(outcome.QuarantineMachineFolder);
        var manifest = QuarantineStore.ReadManifest(quarantine);
        Assert.NotNull(manifest);
        Assert.Equal(LeftoverLane.User, manifest!.Lane);
        Assert.Equal(CleanupLeftoverQuarantine.ProgramName, manifest.Program);
        Assert.Equal(folder, Assert.Single(manifest.Items).OriginalPath);

        var restored = await new QuarantineRestorer(new LoggingService(), tree.Roots)
            .RestoreAsync(quarantine, LeftoverLane.User, CancellationToken.None);
        Assert.Equal(new QuarantineRestoreResult(1, 0, 0), restored);
        Assert.True(File.Exists(Path.Combine(folder, "data.txt")));
    }

    [Fact]
    public void Moving_a_one_megabyte_folder_reports_it_as_quarantined_and_frees_nothing()
    {
        using var tree = new LeftoverTree();
        var folder = tree.Folder("AppData", "Roaming", "BigTool");
        var root = QuarantineStore.UserRoot(tree.LocalAppData);

        var outcome = MoveUser(tree, [folder], [Candidate(folder, 1024 * 1024)], root, out _);

        Assert.Equal(0, outcome.FreedBytes);
        Assert.Equal(1024 * 1024, outcome.QuarantinedBytes);
        Assert.Equal(1, outcome.DeletedFiles);
    }

    [Fact]
    public void A_stop_part_way_keeps_the_figures_of_what_already_moved_and_still_prunes()
    {
        using var tree = new LeftoverTree();
        var folders = Enumerable.Range(0, 4).Select(i => tree.Folder("AppData", "Roaming", "OldTool" + i)).ToList();
        var root = QuarantineStore.UserRoot(tree.LocalAppData);
        using var cts = new CancellationTokenSource();
        var pruned = 0;

        var outcome = CleanupLeftoverQuarantine.Move(
            folders, LeftoverLane.User, new LoggingService(), cts.Token,
            () => folders.Select(f => Candidate(f)).ToList(), tree.Roots,
            () => QuarantineSession.OpenUser(CleanupLeftoverQuarantine.ProgramName, new LoggingService(), root),
            () => pruned++,
            afterMove: moved =>
            {
                if (moved == 2)
                    cts.Cancel();
            });

        Assert.True(outcome.WasStopped);
        Assert.Equal(2, outcome.DeletedFiles);
        Assert.Equal(2, outcome.SkippedFiles);
        Assert.Equal(2 * 4096, outcome.QuarantinedBytes);
        Assert.Equal(1, pruned);
        Assert.False(Directory.Exists(folders[0]));
        Assert.False(Directory.Exists(folders[1]));
        Assert.True(Directory.Exists(folders[2]));
        Assert.True(Directory.Exists(folders[3]));
    }

    [Fact]
    public void A_failure_part_way_keeps_the_figures_of_what_already_moved_and_flags_the_outcome_failed()
    {
        using var tree = new LeftoverTree();
        var folders = Enumerable.Range(0, 4).Select(i => tree.Folder("AppData", "Roaming", "OldTool" + i)).ToList();
        var root = QuarantineStore.UserRoot(tree.LocalAppData);
        var pruned = 0;

        var outcome = CleanupLeftoverQuarantine.Move(
            folders, LeftoverLane.User, new LoggingService(), CancellationToken.None,
            () => folders.Select(f => Candidate(f)).ToList(), tree.Roots,
            () => QuarantineSession.OpenUser(CleanupLeftoverQuarantine.ProgramName, new LoggingService(), root),
            () => pruned++,
            afterMove: moved =>
            {
                if (moved == 2)
                    throw new InvalidOperationException("the third folder broke the move");
            });

        Assert.True(outcome.Failed);
        Assert.False(outcome.WasStopped);
        Assert.Equal(2, outcome.DeletedFiles);
        Assert.Equal(2, outcome.SkippedFiles);
        Assert.Equal(2 * 4096, outcome.QuarantinedBytes);
        Assert.Equal(1, pruned);
        Assert.True(Directory.Exists(folders[2]));
    }

    [Fact]
    public void A_pick_that_discovery_no_longer_offers_stays_in_place_and_counts_as_skipped()
    {
        using var tree = new LeftoverTree();
        var stale = tree.Folder("AppData", "Roaming", "NowInUse");
        var offered = tree.Folder("AppData", "Roaming", "OldTool");
        var root = QuarantineStore.UserRoot(tree.LocalAppData);

        var outcome = MoveUser(tree, [stale, offered], [Candidate(offered)], root, out _);

        Assert.Equal(new CleanupOutcome(0, 1, 1, QuarantinedBytes: 4096), outcome with { QuarantineUserFolder = null });
        Assert.True(File.Exists(Path.Combine(stale, "data.txt")));
        Assert.False(Directory.Exists(offered));
    }

    [Fact]
    public void A_candidate_of_the_other_lane_is_not_moved_by_a_user_pass()
    {
        using var tree = new LeftoverTree();
        var machine = Path.Combine(tree.ProgramFiles, "OldSuite");
        Directory.CreateDirectory(machine);
        File.WriteAllText(Path.Combine(machine, "data.txt"), "x");
        var root = QuarantineStore.UserRoot(tree.LocalAppData);

        var outcome = MoveUser(tree, [machine], [Candidate(machine)], root, out _);

        Assert.Equal(new CleanupOutcome(0, 0, 1), outcome);
        Assert.True(File.Exists(Path.Combine(machine, "data.txt")));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void No_pick_opens_no_quarantine_folder()
    {
        using var tree = new LeftoverTree();
        var root = QuarantineStore.UserRoot(tree.LocalAppData);

        var outcome = MoveUser(tree, [], [], root, out _);

        Assert.Equal(new CleanupOutcome(0, 0, 0), outcome);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void A_quarantine_that_cannot_be_made_leaves_every_pick_where_it_is()
    {
        using var tree = new LeftoverTree();
        var folder = tree.Folder("AppData", "Roaming", "OldTool");

        var outcome = CleanupLeftoverQuarantine.Move(
            [folder], LeftoverLane.User, new LoggingService(), CancellationToken.None,
            () => [Candidate(folder)], tree.Roots, () => null, () => { });

        Assert.Equal(new CleanupOutcome(0, 0, 1), outcome);
        Assert.True(File.Exists(Path.Combine(folder, "data.txt")));
    }

    [Fact]
    public void The_worker_result_carries_the_outcome_of_the_row_and_caps_the_paths()
    {
        var seen = new List<string>();
        var command = new CleanupCommand
        {
            Command = CleanupWorker.LeftoverQuarantineCommand,
            CallerSid = "S-1-5-21-1-2-3-1001",
            SelectedLeftoverPaths = [.. Enumerable.Range(0, CleanupWorker.MaxSelectedLeftovers + 20).Select(i => $@"C:\x\{i}")],
        };

        var message = CleanupWorker.LeftoverQuarantineResult(command, "s-1-5-21-1-2-3-1001", paths =>
        {
            seen.AddRange(paths);
            return new CleanupOutcome(0, 3, 2, QuarantinedBytes: 900);
        });

        Assert.Equal("result", message.Type);
        Assert.Equal("leftover-programs", message.Id);
        Assert.Equal(0, message.Freed);
        Assert.Equal(900, message.QuarantinedBytes);
        Assert.Equal(3, message.Files);
        Assert.Equal(2, message.Skipped);
        Assert.Equal(CleanupWorker.MaxSelectedLeftovers, seen.Count);
    }

    [Theory]
    [InlineData("S-1-5-21-1-2-3-1001", "S-1-5-21-1-2-3-1002")]
    [InlineData("S-1-5-21-1-2-3-1001", null)]
    [InlineData(null, "S-1-5-21-1-2-3-1001")]
    [InlineData("", "")]
    public void A_helper_running_as_another_account_than_the_caller_moves_nothing(string? callerSid, string? workerSid)
    {
        var moveCalled = false;
        var warned = new List<string>();
        var command = new CleanupCommand
        {
            Command = CleanupWorker.LeftoverQuarantineCommand,
            CallerSid = callerSid,
            SelectedLeftoverPaths = [@"C:\ProgramData\Old", @"C:\ProgramData\Other", @"c:\programdata\old"],
        };

        var message = CleanupWorker.LeftoverQuarantineResult(command, workerSid, _ =>
        {
            moveCalled = true;
            return new CleanupOutcome(1, 1, 0);
        }, warned.Add);

        Assert.False(moveCalled);
        Assert.Equal("result", message.Type);
        Assert.Equal(2, message.Skipped);
        Assert.Equal(0, message.Freed);
        Assert.Equal(0, message.Files);
        Assert.False(message.Failed);
        Assert.Single(warned);
    }

    [Fact]
    public void A_helper_running_as_the_caller_still_moves_the_picks()
    {
        var command = new CleanupCommand
        {
            Command = CleanupWorker.LeftoverQuarantineCommand,
            CallerSid = "S-1-5-21-1-2-3-1001",
            SelectedLeftoverPaths = [@"C:\ProgramData\Old"],
        };

        var message = CleanupWorker.LeftoverQuarantineResult(command, "S-1-5-21-1-2-3-1001", _ => new CleanupOutcome(0, 1, 0, QuarantinedBytes: 10));

        Assert.Equal(0, message.Freed);
        Assert.Equal(10, message.QuarantinedBytes);
        Assert.Equal(1, message.Files);
    }

    [Fact]
    public void The_quarantined_bytes_of_the_helper_reach_the_outcome_of_the_row()
    {
        var message = new CleanupWorkerMessage { Type = "result", Id = "leftover-programs", Files = 2, QuarantinedBytes = 5000 };

        var (state, _) = CleanupViewModel.ApplySingleTargetMessage(CleanupViewModel.SingleTargetCleanupState.Initial, message);

        Assert.True(state.Finished);
        Assert.Equal(0, state.Outcome!.Value.FreedBytes);
        Assert.Equal(5000, state.Outcome.Value.QuarantinedBytes);
    }

    [Fact]
    public void The_helper_reply_of_a_failed_quarantine_still_carries_what_moved()
    {
        var command = new CleanupCommand
        {
            Command = CleanupWorker.LeftoverQuarantineCommand,
            CallerSid = "S-1-5-21-1-2-3-1001",
            SelectedLeftoverPaths = [@"C:\ProgramData\Old"],
        };

        var message = CleanupWorker.LeftoverQuarantineResult(
            command, "S-1-5-21-1-2-3-1001", _ => new CleanupOutcome(0, 4, 1, WasStopped: true, QuarantinedBytes: 900, Failed: true));

        Assert.True(message.Failed);
        Assert.True(message.Stopped);
        Assert.Equal(4, message.Files);
        Assert.Equal(900, message.QuarantinedBytes);
    }

    [Fact]
    public void A_failed_machine_reply_credits_the_folders_that_moved_and_skips_the_rest()
    {
        var reply = new CleanupWorkerMessage { Type = "result", Id = "leftover-programs", Files = 4, QuarantinedBytes = 900, Failed = true };
        var (state, _) = CleanupViewModel.ApplySingleTargetMessage(CleanupViewModel.SingleTargetCleanupState.Initial, reply);

        var machine = CleanupViewModel.MachineLeftoverOutcome(state.Outcome!.Value, machineCount: 10);

        Assert.False(machine.Failed);
        Assert.Equal(4, machine.DeletedFiles);
        Assert.Equal(6, machine.SkippedFiles);
        Assert.Equal(900, machine.QuarantinedBytes);
    }

    [Fact]
    public void A_failed_machine_reply_without_figures_counts_every_pick_as_skipped()
    {
        var machine = CleanupViewModel.MachineLeftoverOutcome(new CleanupOutcome(0, 0, 0, Failed: true), machineCount: 3);

        Assert.Equal(0, machine.DeletedFiles);
        Assert.Equal(3, machine.SkippedFiles);
        Assert.Equal(0, machine.QuarantinedBytes);
    }

    [Fact]
    public void A_stopped_machine_lane_makes_the_combined_outcome_stopped()
    {
        var user = new CleanupOutcome(0, 2, 0, QuarantinedBytes: 100);
        var machine = CleanupViewModel.MachineLeftoverOutcome(new CleanupOutcome(0, 1, 0, WasStopped: true, QuarantinedBytes: 50), machineCount: 3);

        var combined = CleanupViewModel.CombineLeftoverOutcomes(user, machine);

        Assert.True(combined.WasStopped);
        Assert.Equal(3, combined.DeletedFiles);
        Assert.Equal(150, combined.QuarantinedBytes);
    }

    [Fact]
    public void A_stopped_machine_reply_that_also_failed_keeps_its_stop_flag()
    {
        var machine = CleanupViewModel.MachineLeftoverOutcome(new CleanupOutcome(0, 1, 0, WasStopped: true, Failed: true), machineCount: 3);

        Assert.True(machine.WasStopped);
        Assert.Equal(2, machine.SkippedFiles);
    }

    [Fact]
    public void A_failed_user_lane_makes_the_combined_outcome_failed()
    {
        var user = new CleanupOutcome(0, 1, 2, QuarantinedBytes: 40, Failed: true);
        var machine = new CleanupOutcome(0, 2, 0, QuarantinedBytes: 60);

        var combined = CleanupViewModel.CombineLeftoverOutcomes(user, machine);

        Assert.True(combined.Failed);
        Assert.False(combined.WasStopped);
        Assert.Equal(3, combined.DeletedFiles);
        Assert.Equal(2, combined.SkippedFiles);
    }

    [Fact]
    public async Task A_cleanup_leftover_move_is_listed_by_the_history_and_restores_to_the_original_path()
    {
        using var tree = new LeftoverTree();
        var folder = tree.Folder("AppData", "Roaming", "OldTool");
        var root = QuarantineStore.UserRoot(tree.LocalAppData);

        var outcome = MoveUser(tree, [folder], [Candidate(folder)], root, out _);

        // The history line is built from the outcome and offers the same restore the uninstaller's leftovers get.
        var entry = CleanupViewModel.QuarantineHistoryEntry("Leftovers", outcome.QuarantineUserFolder, outcome.QuarantineMachineFolder);
        Assert.NotNull(entry);
        Assert.True(new ViewModels.History.HistoryRowViewModel(entry!, onRestoreLeftovers: _ => Task.CompletedTask).CanRestoreLeftovers);

        // The folder it names is the one the shared restorer takes back to the old place.
        var quarantine = QuarantineStore.ResolveFolder(root, entry.QuarantineUser);
        Assert.NotNull(quarantine);
        var restored = await new QuarantineRestorer(new LoggingService(), tree.Roots)
            .RestoreAsync(quarantine!, LeftoverLane.User, CancellationToken.None);
        Assert.Equal(new QuarantineRestoreResult(1, 0, 0), restored);
        Assert.True(File.Exists(Path.Combine(folder, "data.txt")));
    }

    [Fact]
    public async Task Old_program_folders_removed_in_the_uninstaller_get_a_history_row_that_restores_them()
    {
        using var tree = new LeftoverTree();
        var folder = tree.Folder("AppData", "Roaming", "OldTool");
        var root = QuarantineStore.UserRoot(tree.LocalAppData);
        var outcome = MoveUser(tree, [folder], [Candidate(folder)], root, out _);
        Assert.False(Directory.Exists(folder));

        var entry = UninstallerBackend.HistoryForOldProgramFolders(outcome, "Leftover programs");

        Assert.NotNull(entry);
        Assert.Equal("uninstaller", entry!.SourceId);
        Assert.Equal("leftovers", entry.Action);
        Assert.Equal(outcome.QuarantineUserFolder, entry.QuarantineUser);
        var asked = new List<HistoryEntry>();
        var row = new ViewModels.History.HistoryRowViewModel(entry, onRestoreLeftovers: e => { asked.Add(e); return Task.CompletedTask; });
        Assert.True(row.CanRestoreLeftovers);
        row.RestoreLeftoversCommand.Execute(null);
        var asked1 = Assert.Single(asked);

        var restored = await new QuarantineRestorer(new LoggingService(), tree.Roots).RestoreAsync(
            QuarantineStore.ResolveFolder(root, asked1.QuarantineUser)!, LeftoverLane.User, CancellationToken.None);
        Assert.Equal(new QuarantineRestoreResult(1, 0, 0), restored);
        Assert.True(File.Exists(Path.Combine(folder, "data.txt")));
    }

    [Fact]
    public void Old_program_folders_that_were_not_quarantined_leave_no_history_row()
    {
        Assert.Null(UninstallerBackend.HistoryForOldProgramFolders(new CleanupOutcome(0, 0, 1), "Leftover programs"));
        Assert.Null(UninstallerBackend.HistoryForOldProgramFolders(
            new CleanupOutcome(0, 1, 0, QuarantineUserFolder: @"..\evil"), "Leftover programs"));
    }

    [Fact]
    public void The_quarantine_folder_of_the_helper_travels_in_its_reply_and_reaches_the_outcome()
    {
        var command = new CleanupCommand
        {
            Command = CleanupWorker.LeftoverQuarantineCommand,
            CallerSid = "S-1-5-21-1-2-3-1001",
            SelectedLeftoverPaths = [@"C:\ProgramData\Old"],
        };
        const string folder = "2026-12-01_101500";

        var message = CleanupWorker.LeftoverQuarantineResult(
            command, "S-1-5-21-1-2-3-1001", _ => new CleanupOutcome(0, 1, 0, QuarantinedBytes: 10, QuarantineMachineFolder: folder));
        var (state, _) = CleanupViewModel.ApplySingleTargetMessage(CleanupViewModel.SingleTargetCleanupState.Initial, message);

        Assert.Equal(folder, message.QuarantineFolder);
        Assert.Equal(folder, state.Outcome!.Value.QuarantineMachineFolder);
    }

    [Fact]
    public void A_reply_that_names_no_valid_quarantine_folder_leaves_the_outcome_without_one()
    {
        var message = new CleanupWorkerMessage { Type = "result", Id = "leftover-programs", Files = 1, QuarantineFolder = @"..\..\Windows" };

        var (state, _) = CleanupViewModel.ApplySingleTargetMessage(CleanupViewModel.SingleTargetCleanupState.Initial, message);

        Assert.Null(state.Outcome!.Value.QuarantineMachineFolder);
    }

    [Fact]
    public void The_combined_leftover_outcome_keeps_the_folder_of_each_lane()
    {
        var user = new CleanupOutcome(0, 1, 0, QuarantinedBytes: 1, QuarantineUserFolder: "2026-12-01_101500");
        var machine = new CleanupOutcome(0, 1, 0, QuarantinedBytes: 1, QuarantineMachineFolder: "2026-12-01_101501");

        var combined = CleanupViewModel.CombineLeftoverOutcomes(user, machine);

        Assert.Equal("2026-12-01_101500", combined.QuarantineUserFolder);
        Assert.Equal("2026-12-01_101501", combined.QuarantineMachineFolder);
    }

    [Fact]
    public void A_clean_machine_reply_is_taken_as_it_is()
    {
        var reported = new CleanupOutcome(0, 2, 1, QuarantinedBytes: 50);

        Assert.Equal(reported, CleanupViewModel.MachineLeftoverOutcome(reported, machineCount: 3));
    }
}
