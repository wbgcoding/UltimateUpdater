using System.IO;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Cleanup;
using UltimateUpdater.ViewModels.History;

namespace UltimateUpdater.Tests;

/// <summary>The leftover programs row quarantines its folders: the cleanup history offers the restore for them and the
/// app history lists them with the uninstaller's own entries.</summary>
public partial class CleanupViewModelTests
{
    private static string Stamp(int daysAgo) => DateTime.Now.AddDays(-daysAgo).ToString("yyyy-MM-dd_HHmmss");

    /// <summary>A quarantine folder in the user root (test data directory), as a finished move leaves it.</summary>
    private static string PlantQuarantine(string name)
    {
        var folder = Path.Combine(QuarantineStore.UserRoot(), name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static CleanupHistoryArea LeftoverArea(string? user, string? machine = null) =>
        new() { Id = CleanupViewModel.LeftoverAreaId, TitleKey = "CleanupGroupLeftovers", QuarantineUser = user, QuarantineMachine = machine };

    [Fact]
    public void The_leftover_area_shows_the_restore_while_its_quarantine_folder_is_there_and_young()
    {
        var name = Stamp(1);
        var folder = PlantQuarantine(name);
        try
        {
            var viewModel = Create(CreateSettings());
            var area = LeftoverArea(name);

            var shown = new CleanupHistoryAreaViewModel(area, _ => Task.FromResult("x"), viewModel.RestoreBackupExists);
            var gone = new CleanupHistoryAreaViewModel(LeftoverArea(Stamp(3)), _ => Task.FromResult("x"), viewModel.RestoreBackupExists);
            var expired = new CleanupHistoryAreaViewModel(LeftoverArea(Stamp(20)), _ => Task.FromResult("x"), viewModel.RestoreBackupExists);

            Assert.True(shown.ShowsRestore);
            Assert.True(shown.CanRestore);
            Assert.False(gone.ShowsRestore);
            Assert.True(gone.BackupMissing);
            Assert.False(expired.ShowsRestore);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Restoring_a_leftover_area_asks_first_then_restores_the_named_quarantine_folders()
    {
        var name = Stamp(2);
        var folder = PlantQuarantine(name);
        try
        {
            var viewModel = Create(CreateSettings());
            string? asked = null;
            viewModel.ConfirmRestoreOverride = (_, body) =>
            {
                asked = body;
                return true;
            };
            (string?, string?) sent = default;
            viewModel.RestoreQuarantineOverride = (user, machine) =>
            {
                sent = (user, machine);
                return Task.FromResult(new UninstallRestoreOutcome(new QuarantineRestoreResult(2, 0, 0), false, false));
            };

            var line = await viewModel.RestoreFromHistoryAsync(LeftoverArea(name, Stamp(1)));

            Assert.Equal(LocText("CleanupRestoreQuarantineBody"), asked);
            Assert.Equal((name, Stamp(1)), sent);
            Assert.Equal(string.Format(LocText("HistoryRestoreResult"), 2, 0, 0), line);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Declining_the_question_leaves_the_quarantine_alone()
    {
        var name = Stamp(2);
        var folder = PlantQuarantine(name);
        try
        {
            var viewModel = Create(CreateSettings());
            viewModel.ConfirmRestoreOverride = (_, _) => false;
            var restored = false;
            viewModel.RestoreQuarantineOverride = (_, _) =>
            {
                restored = true;
                return Task.FromResult(new UninstallRestoreOutcome(new QuarantineRestoreResult(1, 0, 0), false, false));
            };

            var line = await viewModel.RestoreFromHistoryAsync(LeftoverArea(name));

            Assert.False(restored);
            Assert.Equal(string.Empty, line);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_cleanup_run_of_leftovers_gets_a_history_line_the_restore_list_accepts()
    {
        var user = Stamp(0);
        var machine = Stamp(0) + "_2";

        var entry = CleanupViewModel.QuarantineHistoryEntry("Leftovers", user, machine);

        Assert.NotNull(entry);
        Assert.Equal("leftovers", entry!.Action);
        Assert.True(entry.Success);
        Assert.Equal(user, entry.QuarantineUser);
        Assert.Equal(machine, entry.QuarantineMachine);
        var row = new HistoryRowViewModel(entry, onRestoreLeftovers: _ => Task.CompletedTask);
        Assert.True(row.CanRestoreLeftovers);
    }

    [Fact]
    public void A_run_that_quarantined_nothing_leaves_no_history_line_and_a_bad_name_is_dropped()
    {
        Assert.Null(CleanupViewModel.QuarantineHistoryEntry("Leftovers", null, null));
        Assert.Null(CleanupViewModel.QuarantineHistoryEntry("Leftovers", @"..\evil", "x"));

        var entry = CleanupViewModel.QuarantineHistoryEntry("Leftovers", @"..\evil", Stamp(0));

        Assert.Null(entry!.QuarantineUser);
        Assert.Equal(Stamp(0), entry.QuarantineMachine);
    }
}
