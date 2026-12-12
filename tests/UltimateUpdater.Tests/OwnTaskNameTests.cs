using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

public sealed class OwnTaskNameTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const string Exe = @"C:\Program Files\UltimateUpdater\UltimateUpdater.exe";

    [Theory]
    [InlineData(@"\UltimateUpdater Scan S-1-5-21-1-2-3-1001")]
    [InlineData(@"\UltimateUpdater Update S-1-5-21-1-2-3-1001")]
    [InlineData(@"\UltimateUpdater StartupGuard S-1-5-21-1-2-3-1001")]
    [InlineData(@"\UltimateUpdater Cleanup-weekly S-1-5-21-1-2-3-1001")]
    [InlineData(@"\UltimateUpdater Task-my-job S-1-5-21-1-2-3-1001")]
    [InlineData(@"\ultimateupdater scan S-1-5-21-1-2-3-1001")]
    public void The_apps_own_root_tasks_are_recognised(string path) => Assert.True(OwnTaskName.Is(path));

    [Theory]
    [InlineData(@"\Vendor\UltimateUpdater Sync")]
    [InlineData(@"\Microsoft\Windows\Foo\UltimateUpdater Scan S-1-5-21-1-2-3-1001")]
    [InlineData(@"\UltimateUpdater Sync")]
    [InlineData(@"\UltimateUpdater Scan")]
    [InlineData(@"\UltimateUpdater Scan S-1-5-21-1-2-3-1001 extra")]
    [InlineData(@"\UltimateUpdater Other S-1-5-21-1-2-3-1001")]
    [InlineData(@"UltimateUpdater Scan S-1-5-21-1-2-3-1001")]
    [InlineData(@"\OneDrive Scan S-1-5-21-1-2-3-1001")]
    [InlineData("")]
    [InlineData(null)]
    public void A_foreign_or_malformed_task_is_not_the_apps_own(string? path) => Assert.False(OwnTaskName.Is(path));

    [Fact]
    public void The_task_name_the_app_creates_is_always_recognised()
    {
        foreach (var jobId in new[] { "scan", "update", "startup-guard", "cleanup-weekly", "task-my-job" })
            Assert.True(OwnTaskName.Is(@"\" + TaskSchedulerClient.TaskName(jobId, Sid)), jobId);
    }

    [Fact]
    public void The_reader_form_also_needs_the_apps_own_exe()
    {
        var path = @"\UltimateUpdater Scan " + Sid;

        Assert.True(OwnTaskName.Is(path, Exe, Exe));
        Assert.True(OwnTaskName.Is(path, "\"" + Exe.ToUpperInvariant() + "\"", Exe));
        Assert.False(OwnTaskName.Is(path, @"C:\Evil\payload.exe", Exe));
        Assert.False(OwnTaskName.Is(path, null, Exe));
        Assert.False(OwnTaskName.Is(path, Exe, null));
        Assert.False(OwnTaskName.Is(@"\Vendor\UltimateUpdater Sync", Exe, Exe));
    }
}
