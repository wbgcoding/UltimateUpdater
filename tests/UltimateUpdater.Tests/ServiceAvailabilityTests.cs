using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

public class ServiceAvailabilityTests
{
    private const string Exe = @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe";

    private static ServiceFacts Facts(
        bool useService = true, bool backgroundTasks = true, bool perMachine = true,
        ServiceInfo? service = null, bool needed = true) =>
        new(useService, backgroundTasks, perMachine,
            service ?? new ServiceInfo(ServiceLookup.Missing, null), Exe, needed);

    private static ServiceInfo Running(string exe = Exe) =>
        new(ServiceLookup.Found, ServiceRegistration.BuildBinaryPath(exe));

    [Fact]
    public void A_portable_or_per_user_copy_uses_the_task_scheduler()
    {
        var result = ServiceAvailability.Decide(Facts(perMachine: false, service: Running()));

        Assert.Equal(BackgroundRoute.TaskScheduler, result.Route);
        Assert.False(result.ServiceNeeded);
    }

    [Fact]
    public void A_per_machine_install_with_a_plan_and_no_service_needs_one()
    {
        var result = ServiceAvailability.Decide(Facts());

        Assert.Equal(BackgroundRoute.TaskScheduler, result.Route);
        Assert.True(result.ServiceNeeded);
    }

    [Fact]
    public void A_per_machine_install_with_nothing_scheduled_needs_no_service()
    {
        Assert.False(ServiceAvailability.Decide(Facts(needed: false)).ServiceNeeded);
    }

    [Fact]
    public void The_switch_off_means_the_task_scheduler_and_never_a_setup()
    {
        var result = ServiceAvailability.Decide(Facts(useService: false, service: Running()));

        Assert.Equal(BackgroundRoute.TaskScheduler, result.Route);
        Assert.False(result.ServiceNeeded);
    }

    [Fact]
    public void A_service_for_this_exe_is_the_route()
    {
        var result = ServiceAvailability.Decide(Facts(service: Running()));

        Assert.Equal(BackgroundRoute.Service, result.Route);
        Assert.False(result.ServiceNeeded);
    }

    [Fact]
    public void A_service_that_runs_another_folder_is_not_the_route()
    {
        var result = ServiceAvailability.Decide(Facts(service: Running(@"C:\Program Files\Other\UltimateUpdater.exe")));

        Assert.NotEqual(BackgroundRoute.Service, result.Route);
        Assert.False(result.ServiceNeeded);
    }

    [Fact]
    public void A_service_manager_that_cannot_be_asked_changes_nothing()
    {
        var result = ServiceAvailability.Decide(Facts(service: new ServiceInfo(ServiceLookup.Unknown, null)));

        Assert.Equal(BackgroundRoute.TaskScheduler, result.Route);
        Assert.False(result.ServiceNeeded);
    }

    [Fact]
    public void Without_background_tasks_the_fallback_is_the_apps_own_timer()
    {
        Assert.Equal(BackgroundRoute.InProcess, ServiceAvailability.Decide(Facts(backgroundTasks: false, perMachine: false)).Route);
    }

    [Theory]
    [InlineData(true, @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe", true)]
    [InlineData(false, @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe", false)]
    [InlineData(true, @"C:\Users\someone\AppData\Local\Programs\UltimateUpdater\UltimateUpdater.exe", false)]
    [InlineData(true, @"E:\Tools\UltimateUpdater.exe", false)]
    public void A_per_machine_install_needs_the_marker_and_a_program_files_folder(bool marker, string exe, bool expected)
    {
        Assert.Equal(expected, ServiceAvailability.IsPerMachineInstall(marker, exe, @"C:\Program Files"));
    }

    [Fact]
    public void Only_a_scheduled_update_plan_or_task_timer_needs_the_service()
    {
        Assert.False(ServiceAvailability.SomethingNeedsService(new AutomationSettings()));

        var update = new AutomationSettings { Update = { Enabled = true } };
        Assert.True(ServiceAvailability.SomethingNeedsService(update));

        var plan = new AutomationSettings { CleanupPlans = [new CleanupPlan { Enabled = true }] };
        Assert.True(ServiceAvailability.SomethingNeedsService(plan));

        var disabledPlan = new AutomationSettings { CleanupPlans = [new CleanupPlan { Enabled = false }] };
        Assert.False(ServiceAvailability.SomethingNeedsService(disabledPlan));

        var offPlan = new AutomationSettings
        {
            CleanupPlans = [new CleanupPlan { Schedule = new AutomationSchedule { Kind = ScheduleKind.Off } }],
        };
        Assert.False(ServiceAvailability.SomethingNeedsService(offPlan));

        var timer = new AutomationSettings
        {
            CustomTaskTimers = [new CustomTaskTimer { Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } }],
        };
        Assert.True(ServiceAvailability.SomethingNeedsService(timer));
    }
}
