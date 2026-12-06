using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

/// <summary>Registers one far-future task of its own in the real Task Scheduler and always deletes it again.</summary>
[Trait("Layer", "Integration")]
public class TaskSchedulerClientTests
{
    [Fact]
    public void A_task_can_be_registered_listed_and_deleted_and_never_runs()
    {
        var sid = TaskSchedulerClient.CurrentSid();
        var client = new TaskSchedulerClient();
        var name = $"UltimateUpdater Test-{Guid.NewGuid():D} {sid}";

        // A one-off trigger in 2099 and an action that does nothing: nothing ever starts from this test.
        var xml = AutomationTaskXml.Build(
            new AutomationTaskRequest("scan", new AutomationSchedule { Kind = ScheduleKind.Off }, false, @"C:\Windows\System32\cmd.exe", sid),
            new DateTime(2099, 1, 1))
            .Replace("<Triggers>", "<Triggers><TimeTrigger><StartBoundary>2099-01-01T00:00:00</StartBoundary><Enabled>true</Enabled></TimeTrigger>")
            .Replace("--background scan", "/c exit");

        try
        {
            Assert.True(client.Upsert(name, xml, out var error), error);
            Assert.Contains(client.ListOwn(), task => task.Name == name);

            // Registering the same name again replaces it.
            Assert.True(client.Upsert(name, xml, out error), error);
            Assert.Single(client.ListOwn(), task => task.Name == name);
        }
        finally
        {
            client.Delete(name);
        }

        Assert.DoesNotContain(client.ListOwn(), task => task.Name == name);
    }

    [Fact]
    public void A_name_that_is_not_the_apps_own_is_refused_without_calling_windows()
    {
        var client = new TaskSchedulerClient(sid: "S-1-5-21-1-2-3-1001");

        Assert.False(client.Upsert("OneDrive Standalone Update Task", "<x/>", out var error));
        Assert.NotNull(error);
        Assert.False(client.Delete("OneDrive Standalone Update Task"));
    }
}
