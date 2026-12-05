using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>What the uninstall confirmation shows: the headline, the freed size with its unknown-size remark, the fold, the restore point and the acknowledge sentence.</summary>
[Collection("UiLanguage")]
public class UninstallConfirmViewModelTests
{
    private static UninstallRowViewModel Row(string name, long? size = null, CleanupRiskLevel level = CleanupRiskLevel.Safe, UninstallRiskReason reason = UninstallRiskReason.Ordinary)
    {
        LocalizationService.Instance.Apply("en");
        return new UninstallRowViewModel(UninstallerViewModelTests.Listing(name, level, reason, size: size));
    }

    private static UninstallConfirmViewModel Confirm(bool restorePoint = false, params UninstallRowViewModel[] rows)
    {
        LocalizationService.Instance.Apply("en");
        return new UninstallConfirmViewModel(rows, restorePoint);
    }

    [Fact]
    public void The_summary_adds_up_the_known_sizes_and_counts_the_rows_without_one()
    {
        var vm = Confirm(false, Row("A", 1024L * 1024 * 1024), Row("B", 512L * 1024 * 1024), Row("C"), Row("D", 0));

        Assert.Equal(1536L * 1024 * 1024, vm.KnownBytes);
        Assert.Equal(2, vm.UnknownSizeCount);
        Assert.Equal("Frees about 1.5 GB \u00B7 2 without a known size", vm.SummaryText);
        Assert.True(vm.HasSummary);
    }

    [Fact]
    public void The_summary_has_no_unknown_part_when_every_size_is_known()
    {
        var vm = Confirm(false, Row("A", 100L * 1024 * 1024), Row("B", 50L * 1024 * 1024));

        Assert.Equal(0, vm.UnknownSizeCount);
        Assert.Equal("Frees about 150.0 MB", vm.SummaryText);
    }

    [Fact]
    public void The_summary_names_only_the_unknown_rows_when_no_size_is_known()
    {
        var vm = Confirm(false, Row("A"), Row("B"));

        Assert.Equal(0, vm.KnownBytes);
        Assert.Equal("2 without a known size", vm.SummaryText);
    }

    [Fact]
    public void The_headline_counts_the_programs_and_has_its_own_wording_for_one()
    {
        Assert.Equal("Uninstall 3 programs?", Confirm(false, Row("A"), Row("B"), Row("C")).Headline);
        Assert.Equal("Uninstall this program?", Confirm(false, Row("A")).Headline);
    }

    [Fact]
    public void More_than_six_rows_show_the_first_six_and_fold_the_rest()
    {
        var rows = Enumerable.Range(1, 9).Select(index => Row($"P{index}")).ToArray();

        var vm = Confirm(false, rows);

        Assert.Equal(["P1", "P2", "P3", "P4", "P5", "P6"], vm.FirstRows.Select(row => row.Name));
        Assert.Equal(["P7", "P8", "P9"], vm.MoreRows.Select(row => row.Name));
        Assert.True(vm.HasMore);
        Assert.Equal("Show 3 more", vm.MoreText);
    }

    [Fact]
    public void Six_rows_or_fewer_have_no_fold()
    {
        var vm = Confirm(false, Enumerable.Range(1, 6).Select(index => Row($"P{index}")).ToArray());

        Assert.Equal(6, vm.FirstRows.Count);
        Assert.False(vm.HasMore);
    }

    [Fact]
    public void The_restore_point_line_follows_what_the_policy_decided()
    {
        Assert.True(Confirm(true, Row("A")).HasRestorePoint);
        Assert.False(Confirm(false, Row("A")).HasRestorePoint);
    }

    [Fact]
    public void The_acknowledge_sentence_appears_only_for_a_risky_row_and_gates_the_confirm_button()
    {
        var plain = Confirm(false, Row("A"), Row("B"));
        Assert.False(plain.HasAcknowledge);
        Assert.Null(plain.AcknowledgeText);
        Assert.True(plain.CanConfirm);

        var risky = Confirm(false, Row("A"), Row("Chip Driver", level: CleanupRiskLevel.Risky, reason: UninstallRiskReason.Driver));
        Assert.True(risky.HasAcknowledge);
        Assert.Equal("I understand these can affect Windows or other programs.", risky.AcknowledgeText);
        Assert.False(risky.CanConfirm);
        risky.Acknowledged = true;
        Assert.True(risky.CanConfirm);
    }

    [Fact]
    public void The_acknowledge_sentence_is_the_german_wording_in_german()
    {
        var rows = new[] { Row("X", level: CleanupRiskLevel.Risky, reason: UninstallRiskReason.Driver) };
        LocalizationService.Instance.Apply("de");
        try
        {
            var vm = new UninstallConfirmViewModel(rows, false);

            Assert.Equal("Mir ist klar, dass diese Einträge Windows oder andere Programme beeinträchtigen können.", vm.AcknowledgeText);
            Assert.Equal("Dieses Programm deinstallieren?", vm.Headline);
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }

    [Fact]
    public void The_own_window_line_shows_when_a_program_has_no_silent_mode()
    {
        var interactive = UninstallerViewModelTests.Listing("Setup") with
        {
            Plan = new UninstallPlan { Method = UninstallMethod.Interactive, Executable = @"C:\Program Files\X\setup.exe", Elevated = true },
        };

        Assert.True(Confirm(false, new UninstallRowViewModel(interactive)).HasOwnWindow);
        Assert.False(Confirm(false, Row("Quiet")).HasOwnWindow);
    }

    [Theory]
    [InlineData(UninstallBackupMode.Always, true)]
    [InlineData(UninstallBackupMode.Off, false)]
    [InlineData(UninstallBackupMode.Automatic, true)]
    public async Task The_viewmodel_builds_the_confirmation_with_the_restore_point_decision_of_the_policy(UninstallBackupMode mode, bool expected)
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("A"));
        backend.BackupMode = mode;
        vm.AllRows.Single().IsSelected = true;

        var confirmation = vm.BuildConfirmation(vm.SelectedRows);

        Assert.Equal(expected, confirmation.HasRestorePoint);
    }
}
