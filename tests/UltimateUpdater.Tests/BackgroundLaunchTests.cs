using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

public class BackgroundLaunchTests
{
    [Theory]
    [InlineData("scan")]
    [InlineData("update")]
    [InlineData("startup-guard")]
    [InlineData("cleanup-a1b2c3")]
    [InlineData("task-my-timer-7")]
    public void A_known_job_id_passes(string id)
    {
        Assert.True(BackgroundLaunch.TryParse(["--background", id], out var launch));
        Assert.Equal(id, launch!.JobId);
    }

    [Fact]
    public void Other_switches_around_the_pair_are_ignored()
    {
        Assert.True(BackgroundLaunch.TryParse(["--mock-sources", "--background", "scan", "--unattended"], out var launch));
        Assert.Equal("scan", launch!.JobId);
    }

    [Theory]
    [InlineData("--background")]
    [InlineData("--background", "../x")]
    [InlineData("--background", "scan", "extra")]
    [InlineData("--background", "SCAN")]
    [InlineData("--background", "Cleanup-abc")]
    [InlineData("--background", "")]
    [InlineData("--background", "scan ")]
    [InlineData("--background", "cleanup-")]
    [InlineData("--background", "unknown")]
    [InlineData("--background", "scan", "--background", "update")]
    [InlineData("scan")]
    public void A_malformed_or_unknown_request_is_refused(params string[] args)
    {
        Assert.False(BackgroundLaunch.TryParse(args, out var launch));
        Assert.Null(launch);
    }

    [Theory]
    [InlineData("cleanup-")]
    [InlineData("task-")]
    public void An_id_of_41_characters_after_the_prefix_is_refused_and_40_passes(string prefix)
    {
        Assert.True(BackgroundLaunch.TryParse(["--background", prefix + new string('a', 40)], out _));
        Assert.False(BackgroundLaunch.TryParse(["--background", prefix + new string('a', 41)], out _));
    }

    [Fact]
    public void The_request_is_recognised_even_when_the_id_is_bad()
    {
        Assert.True(BackgroundLaunch.IsRequested(["--background", "../x"]));
        Assert.False(BackgroundLaunch.IsRequested(["--tray"]));
    }

    [Fact]
    public void The_linger_is_a_quarter_of_an_hour_unless_a_debug_build_is_told_otherwise()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), BackgroundLaunch.ResolveLinger(null));
        Assert.Equal(TimeSpan.FromMinutes(15), BackgroundLaunch.ResolveLinger("not a number"));
#if DEBUG
        Assert.Equal(TimeSpan.FromSeconds(7), BackgroundLaunch.ResolveLinger("7"));
        Assert.Equal(TimeSpan.FromMinutes(15), BackgroundLaunch.ResolveLinger("999999"));
#else
        Assert.Equal(TimeSpan.FromMinutes(15), BackgroundLaunch.ResolveLinger("7"));
#endif
    }

    [Fact]
    public void A_finished_run_without_a_balloon_ends_after_a_few_seconds_not_the_full_linger()
    {
        var full = TimeSpan.FromMinutes(15);

        Assert.Equal(BackgroundLaunch.NoBalloonGrace, BackgroundLaunch.LingerAfterJob(full, balloonShown: false));
        Assert.True(BackgroundLaunch.NoBalloonGrace <= TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void A_run_that_showed_a_balloon_keeps_the_full_linger_so_a_click_finds_the_icon()
    {
        var full = TimeSpan.FromMinutes(15);

        Assert.Equal(full, BackgroundLaunch.LingerAfterJob(full, balloonShown: true));
    }

    [Fact]
    public void A_shorter_configured_linger_is_never_extended()
    {
        var shorter = TimeSpan.FromSeconds(2);

        Assert.Equal(shorter, BackgroundLaunch.LingerAfterJob(shorter, balloonShown: false));
        Assert.Equal(shorter, BackgroundLaunch.LingerAfterJob(shorter, balloonShown: true));
    }
}
