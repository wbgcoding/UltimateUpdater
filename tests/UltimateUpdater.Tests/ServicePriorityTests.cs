using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

public sealed class ServicePriorityTests
{
    [Fact]
    public void The_class_is_set_after_background_mode_so_it_is_the_one_that_stays_reported()
    {
        var calls = new List<string>();

        AutomationService.LowerPriority(
            () => { calls.Add("background"); return true; }, () => calls.Add("class"), () => calls.Add("failure"));

        Assert.Equal(["background", "class"], calls);
    }

    [Fact]
    public void A_refused_class_is_reported_and_never_thrown()
    {
        var failures = 0;

        AutomationService.LowerPriority(
            () => true, () => throw new InvalidOperationException(), () => failures++);

        Assert.Equal(1, failures);
    }

    [Fact]
    public void Refused_background_mode_still_sets_the_class()
    {
        var classSet = false;

        AutomationService.LowerPriority(() => false, () => classSet = true, () => { });

        Assert.True(classSet);
    }
}
