using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private static CleanupTarget RepairTarget(string id) =>
        new(id, "x", "y", CleanupKind.SystemRepair, DefaultEnabled: false, CleanupRiskLevel.Considered, "x");

    private static void TickAll(CleanupViewModel viewModel)
    {
        foreach (var item in viewModel.Items)
            item.IsSelected = true;
    }

    [Fact]
    public void Repair_only_selection_asks_to_run_steps()
    {
        var viewModel = CreateWithTargets(RepairTarget("system-repair-dism"), RepairTarget("system-repair-sfc"), DefragTarget("D"));
        TickAll(viewModel);

        var (headline, warning) = viewModel.BuildConfirmationTexts();

        var loc = LocalizationService.Instance;
        Assert.Equal(string.Format(loc["CleanupConfirmHeadlineSteps"], 3), headline);
        Assert.Equal(loc["CleanupConfirmWarningSteps"], warning);
        Assert.DoesNotContain("Delete", headline);
    }

    [Fact]
    public void One_repair_step_uses_the_singular_headline()
    {
        var viewModel = CreateWithTargets(RepairTarget("system-repair-sfc"));
        TickAll(viewModel);

        var (headline, _) = viewModel.BuildConfirmationTexts();

        Assert.Equal(LocalizationService.Instance["CleanupConfirmHeadlineStepsOne"], headline);
    }

    [Fact]
    public void A_repair_step_a_ticked_superset_covers_is_not_counted()
    {
        var viewModel = CreateWithTargets(RepairTarget("component-resetbase"), RepairTarget("component-cleanup"));
        TickAll(viewModel);

        var (headline, _) = viewModel.BuildConfirmationTexts();

        Assert.Equal(LocalizationService.Instance["CleanupConfirmHeadlineStepsOne"], headline);
    }

    [Fact]
    public void Mixed_selection_keeps_the_delete_headline()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = false;
        var logging = new LoggingService();
        var viewModel = new CleanupViewModel(
            new RecordingCleanupService(logging), logging, settings, history: CreateHistory(),
            catalogBuilder: _ => [FolderTarget("one", @"C:\wu-steps-one"), RepairTarget("system-repair-sfc")]);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        TickAll(viewModel);

        var (headline, warning) = viewModel.BuildConfirmationTexts();

        var loc = LocalizationService.Instance;
        Assert.Equal(string.Format(loc["CleanupConfirmHeadline"], viewModel.SelectedText), headline);
        Assert.Equal(loc["CleanupConfirmWarning"], warning);
    }
}
