using UltimateUpdater.Services.Automation;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.ViewModels.Settings;

namespace UltimateUpdater.Tests;

/// <summary>The automation page: schedules, cleanup plans, the lists of programs and the reset.</summary>
public partial class SettingsViewModelTests
{
    [Fact]
    public void A_schedule_change_is_saved_and_asks_for_a_task_sync()
    {
        var (viewModel, settings) = CreateWithSettings();
        var syncRequests = 0;
        settings.SaveRequested += () => syncRequests++;

        viewModel.ScanSchedule.Kind = ScheduleKind.Daily;

        Assert.Equal(ScheduleKind.Daily, settings.Current.Automation.ScanSchedule.Kind);
        Assert.Equal(1, syncRequests);

        viewModel.ScanSchedule.TimeText = "7:05";

        Assert.Equal("07:05", settings.Current.Automation.ScanSchedule.TimeOfDay);
        Assert.Equal(2, syncRequests);
    }

    [Fact]
    public void An_invalid_time_is_flagged_and_not_saved()
    {
        var (viewModel, settings) = CreateWithSettings();
        viewModel.ScanSchedule.Kind = ScheduleKind.Daily;
        var before = settings.Current.Automation.ScanSchedule.TimeOfDay;
        var syncRequests = 0;
        settings.SaveRequested += () => syncRequests++;

        viewModel.ScanSchedule.TimeText = "25:99";

        Assert.True(viewModel.ScanSchedule.TimeInvalid);
        Assert.Equal(before, settings.Current.Automation.ScanSchedule.TimeOfDay);
        Assert.Equal(0, syncRequests);

        viewModel.ScanSchedule.TimeText = "21:30";

        Assert.False(viewModel.ScanSchedule.TimeInvalid);
        Assert.Equal("21:30", settings.Current.Automation.ScanSchedule.TimeOfDay);
    }

    [Fact]
    public async Task The_service_switch_waits_while_its_removal_runs_and_ignores_a_toggle_meanwhile()
    {
        var (viewModel, settings) = CreateWithSettings();
        var prompt = new TaskCompletionSource<bool>();
        viewModel.AttachAutomation(new SettingsAutomationLinks
        {
            ServiceRouteActive = () => true,
            RemoveService = () => prompt.Task,
        });
        Assert.True(viewModel.UseService);
        Assert.True(viewModel.ServiceSwitchEnabled);

        viewModel.UseService = false;

        Assert.False(viewModel.ServiceSwitchEnabled);
        Assert.False(settings.Current.Automation.UseService);

        // Switched back on while the prompt is open: taken back, the setting stays off.
        viewModel.UseService = true;

        Assert.False(viewModel.UseService);
        Assert.False(settings.Current.Automation.UseService);

        prompt.SetResult(true);
        await Task.Yield();

        Assert.True(viewModel.ServiceSwitchEnabled);
        Assert.False(viewModel.UseService);
        Assert.False(settings.Current.Automation.UseService);
    }

    [Fact]
    public void Ten_cleanup_plans_disable_adding_more()
    {
        var (viewModel, settings) = CreateWithSettings();

        for (var i = 0; i < AutomationSettingsNormalizer.MaxCleanupPlans; i++)
        {
            Assert.True(viewModel.AddCleanupPlanCommand.CanExecute(null));
            viewModel.AddCleanupPlanCommand.Execute(null);
        }

        Assert.Equal(10, viewModel.CleanupPlans.Count);
        Assert.Equal(10, settings.Current.Automation.CleanupPlans.Count);
        Assert.False(viewModel.CanAddCleanupPlan);
        Assert.False(viewModel.AddCleanupPlanCommand.CanExecute(null));
    }

    [Fact]
    public void Removing_a_cleanup_plan_asks_first_and_frees_a_slot()
    {
        var (viewModel, settings) = CreateWithSettings();
        viewModel.AddCleanupPlanCommand.Execute(null);
        var plan = viewModel.CleanupPlans[0];

        viewModel.ConfirmPlanRemoval = () => false;
        plan.RemoveCommand.Execute(null);
        Assert.Single(settings.Current.Automation.CleanupPlans);

        viewModel.ConfirmPlanRemoval = () => true;
        plan.RemoveCommand.Execute(null);
        Assert.Empty(settings.Current.Automation.CleanupPlans);
        Assert.Empty(viewModel.CleanupPlans);
        Assert.True(viewModel.HasNoCleanupPlans);
    }

    /// <summary>The reset replaces the automation settings: the plans are gone from the page and the listener that
    /// removes the scheduled tasks (the app wires its task sync to it) is told.</summary>
    [Fact]
    public void A_reset_clears_the_cleanup_plans_and_tells_the_task_sync_to_remove_its_tasks()
    {
        var (viewModel, settings) = CreateWithSettings();
        viewModel.AddCleanupPlanCommand.Execute(null);
        viewModel.AddCleanupPlanCommand.Execute(null);
        var removeAllCalls = 0;
        settings.WasReset += () => removeAllCalls++;

        settings.Reset();
        viewModel.ReloadFromSettings();

        Assert.Equal(1, removeAllCalls);
        Assert.Empty(viewModel.CleanupPlans);
        Assert.Empty(settings.Current.Automation.CleanupPlans);
        Assert.False(viewModel.BackgroundTasks);
    }

    [Fact]
    public void Releasing_an_excluded_program_removes_its_key()
    {
        var (viewModel, settings) = CreateWithSettings();
        settings.Current.Automation.Update.ExcludedKeys.AddRange(["winget:Some.Tool", "winget:Other.Tool"]);
        viewModel.ReloadFromSettings();
        Assert.Equal(2, viewModel.ExcludedPrograms.Count);

        viewModel.ExcludedPrograms[0].ReleaseCommand.Execute(null);

        Assert.Equal(["winget:Other.Tool"], settings.Current.Automation.Update.ExcludedKeys);
        Assert.Single(viewModel.ExcludedPrograms);

        viewModel.ExcludedPrograms[0].ReleaseCommand.Execute(null);

        Assert.Empty(settings.Current.Automation.Update.ExcludedKeys);
        Assert.True(viewModel.HasNoExcludedPrograms);
    }

    [Fact]
    public void Releasing_a_startup_pin_removes_it()
    {
        var (viewModel, settings) = CreateWithSettings();
        settings.Current.StartupManager.Pins.Add(new StartupPin { Location = "HKCU\\Run", Name = "Helper" });
        viewModel.ReloadFromSettings();
        Assert.Single(viewModel.StartupPins);

        viewModel.StartupPins[0].ReleaseCommand.Execute(null);

        Assert.Empty(settings.Current.StartupManager.Pins);
        Assert.True(viewModel.HasNoStartupPins);
    }

    [Fact]
    public void A_timer_of_a_deleted_task_can_be_removed()
    {
        var (viewModel, settings) = CreateWithSettings();
        settings.Current.Automation.CustomTaskTimers.Add(new CustomTaskTimer { TaskId = Guid.NewGuid().ToString() });

        viewModel.ReloadFromSettings();

        var timer = Assert.Single(viewModel.CustomTaskTimers);
        Assert.True(timer.IsMissing);
        Assert.True(timer.RemoveCommand.CanExecute(null));
        timer.RemoveCommand.Execute(null);
        Assert.Empty(settings.Current.Automation.CustomTaskTimers);
        Assert.True(viewModel.HasNoCustomTasks);
    }

    [Fact]
    public void A_timer_past_the_limit_is_not_kept_and_the_page_says_so()
    {
        var (viewModel, settings) = CreateWithSettings();
        for (var i = 0; i <= AutomationSettingsNormalizer.MaxCustomTaskTimers; i++)
            settings.Current.CustomCleanupTasks.Add(new Services.Cleanup.CustomTasks.CustomCleanupTask { Id = Guid.NewGuid(), Name = "Task " + i });
        viewModel.ReloadFromSettings();
        Assert.Equal(AutomationSettingsNormalizer.MaxCustomTaskTimers + 1, viewModel.CustomTaskTimers.Count);

        foreach (var timer in viewModel.CustomTaskTimers.Take(AutomationSettingsNormalizer.MaxCustomTaskTimers))
            timer.Mode = AutomationMode.Automatic;
        Assert.False(viewModel.CustomTaskTimerCapReached);

        viewModel.CustomTaskTimers[AutomationSettingsNormalizer.MaxCustomTaskTimers].Mode = AutomationMode.Automatic;

        Assert.True(viewModel.CustomTaskTimerCapReached);
        Assert.Equal(AutomationSettingsNormalizer.MaxCustomTaskTimers, settings.Current.Automation.CustomTaskTimers.Count);
    }

    [Fact]
    public void Switching_the_background_switch_on_is_stored()
    {
        var (viewModel, settings) = CreateWithSettings();

        viewModel.BackgroundTasks = true;

        Assert.True(settings.Current.Automation.BackgroundTasks);
        Assert.False(viewModel.ShowBackgroundOffHint);
    }
}
