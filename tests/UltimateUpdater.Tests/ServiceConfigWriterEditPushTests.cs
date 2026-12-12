using System.IO;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

/// <summary>An edit in the open settings window must reach the protected service config once the edits pause, not
/// only when the window closes or the app starts again.</summary>
public class ServiceConfigWriterEditPushTests
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(40);

    private static ServiceConfig ConfigWithJob(string jobId)
    {
        var config = new ServiceConfig();
        config.Jobs.Add(new ServiceJob { JobId = jobId, Schedule = new AutomationSchedule() });
        return config;
    }

    private sealed class Rig
    {
        public Rig(Func<ServiceConfig, bool>? answer = null, bool routeActive = true)
        {
            Settings = new SettingsService(new LoggingService(), Path.Combine(TestTempRun.Create("wu-test-cfgpush-"), "settings.json"));
            Answer = answer ?? (_ => true);
            Writer = new ServiceConfigWriter(
                Settings, elevated: null, new LoggingService(), () => routeActive, () => Built,
                send: config =>
                {
                    Sent.Add(config);
                    return Task.FromResult(Answer(config));
                },
                editQuietPeriod: Quiet, unattended: () => false);
        }

        public SettingsService Settings { get; }

        public ServiceConfigWriter Writer { get; }

        public Func<ServiceConfig, bool> Answer { get; }

        public ServiceConfig Built { get; set; } = new();

        public List<ServiceConfig> Sent { get; } = [];
    }

    [Fact]
    public async Task A_new_plan_is_pushed_after_the_edit_without_closing_the_window()
    {
        var rig = new Rig { Built = ConfigWithJob("cleanup-a1") };

        await rig.Writer.PushAfterEditAsync();

        var sent = Assert.Single(rig.Sent);
        Assert.Equal("cleanup-a1", Assert.Single(sent.Jobs).JobId);
        Assert.NotNull(rig.Settings.Current.Automation.ServiceConfigHash);
        Assert.False(rig.Writer.Pending);
    }

    [Fact]
    public async Task A_burst_of_edits_pushes_once_with_the_last_state()
    {
        var rig = new Rig { Built = ConfigWithJob("cleanup-a1") };

        var first = rig.Writer.PushAfterEditAsync();
        rig.Built = ConfigWithJob("cleanup-a2");
        var second = rig.Writer.PushAfterEditAsync();
        await Task.WhenAll(first, second);

        var sent = Assert.Single(rig.Sent);
        Assert.Equal("cleanup-a2", Assert.Single(sent.Jobs).JobId);
    }

    [Fact]
    public async Task An_edit_that_leaves_the_config_as_it_is_asks_for_nothing()
    {
        var rig = new Rig { Built = ConfigWithJob("cleanup-a1") };
        await rig.Writer.PushAfterEditAsync();
        rig.Sent.Clear();

        await rig.Writer.PushAfterEditAsync();

        Assert.Empty(rig.Sent);
    }

    [Fact]
    public async Task A_declined_prompt_is_not_asked_again_by_later_edits_but_by_an_explicit_push()
    {
        var accept = false;
        var rig = new Rig(_ => accept) { Built = ConfigWithJob("cleanup-a1") };

        await rig.Writer.PushAfterEditAsync();
        await rig.Writer.PushAfterEditAsync();

        Assert.Single(rig.Sent);
        Assert.True(rig.Writer.Pending);

        accept = true;
        await rig.Writer.PushIfChangedAsync();

        Assert.Equal(2, rig.Sent.Count);
        Assert.False(rig.Writer.Pending);
    }

    [Fact]
    public async Task Nothing_is_pushed_while_the_service_is_not_the_route()
    {
        var rig = new Rig(routeActive: false) { Built = ConfigWithJob("cleanup-a1") };

        await rig.Writer.PushAfterEditAsync();

        Assert.Empty(rig.Sent);
    }
}
