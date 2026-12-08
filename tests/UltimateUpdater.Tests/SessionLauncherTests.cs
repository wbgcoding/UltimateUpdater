using System.IO;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

/// <summary>The session launcher decides everything before Windows is called; a fake session layer shows what it asks for.</summary>
public sealed class SessionLauncherTests
{
    private const string SidOne = "S-1-5-21-1004336348-1177238915-682003330-1001";
    private const string SidTwo = "S-1-5-21-1004336348-1177238915-682003330-1002";
    private const string Image = @"C:\Program Files\Ultimate Updater\UltimateUpdater.exe";

    private sealed class FakeWts : IWtsLayer
    {
        public Dictionary<uint, string> Sessions { get; } = [];
        public uint? Console { get; set; }
        public List<WtsStartRequest> Starts { get; } = [];

        public IReadOnlyList<uint> ActiveSessions() => [.. Sessions.Keys];

        public uint? ConsoleSession() => Console;

        public string? UserSid(uint sessionId) => Sessions.GetValueOrDefault(sessionId);

        public DateTimeOffset? LogonTime(uint sessionId) => new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        public LaunchResult Start(WtsStartRequest request)
        {
            Starts.Add(request);
            return new LaunchResult(4242, NotStarted.None);
        }
    }

    private static SessionLauncher Launcher(FakeWts wts, bool trusted = true) =>
        new(wts, Image, ServiceLog.Silent, _ => trusted ? new MemoryStream() : null);

    [Fact]
    public void The_command_line_is_the_quoted_image_then_background_and_the_job_id()
    {
        var wts = new FakeWts { Sessions = { [3] = SidOne } };

        Assert.True(Launcher(wts).Launch(SidOne, "scan"));

        var start = Assert.Single(wts.Starts);
        Assert.Equal($"\"{Image}\" --background scan", start.CommandLine);
        Assert.Equal(Image, start.ApplicationName);
        Assert.Equal(@"C:\Program Files\Ultimate Updater", start.WorkingDirectory);
        Assert.Equal(SessionToken.User, start.Token);
        Assert.Equal(3u, start.SessionId);
        Assert.Equal(SidOne, start.ExpectedSid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("scan --elevated-worker x")]
    [InlineData("scan\" --evil")]
    [InlineData("..\\scan")]
    [InlineData("SCAN\n")]
    public void A_job_id_that_is_not_one_starts_nothing(string jobId)
    {
        var wts = new FakeWts { Sessions = { [3] = SidOne } };

        var result = Launcher(wts).Launch(3, SidOne, jobId);

        Assert.Equal(NotStarted.BadJobId, result.Reason);
        Assert.False(result.Started);
        Assert.Empty(wts.Starts);
    }

    [Fact]
    public void The_console_session_wins_over_another_active_session_of_the_same_account()
    {
        var wts = new FakeWts { Sessions = { [2] = SidOne, [5] = SidOne }, Console = 5 };

        Assert.Equal(5u, Launcher(wts).PickSession(SidOne));
    }

    [Fact]
    public void Without_a_console_session_of_the_account_its_first_active_session_is_used()
    {
        var wts = new FakeWts { Sessions = { [2] = SidTwo, [7] = SidOne }, Console = 2 };

        Assert.Equal(7u, Launcher(wts).PickSession(SidOne));
    }

    [Fact]
    public void An_account_without_a_session_gets_none_and_nothing_is_started()
    {
        var wts = new FakeWts { Sessions = { [2] = SidTwo } };
        var launcher = Launcher(wts);

        Assert.Null(launcher.PickSession(SidOne));
        Assert.Null(launcher.FindSession(SidOne));
        Assert.False(launcher.Launch(SidOne, "scan"));
        Assert.Empty(wts.Starts);
    }

    [Fact]
    public void A_session_of_another_account_is_refused_with_a_sid_mismatch()
    {
        var wts = new FakeWts { Sessions = { [2] = SidTwo } };

        var result = Launcher(wts).Launch(2, SidOne, "scan");

        Assert.Equal(NotStarted.SidMismatch, result.Reason);
        Assert.Empty(wts.Starts);
    }

    [Fact]
    public void A_config_name_that_is_not_an_account_id_starts_nothing()
    {
        var wts = new FakeWts { Sessions = { [2] = "not-a-sid" } };

        var result = Launcher(wts).Launch(2, "not-a-sid", "scan");

        Assert.Equal(NotStarted.SidMismatch, result.Reason);
        Assert.Empty(wts.Starts);
    }

    [Fact]
    public void An_image_that_fails_the_trust_check_is_not_started()
    {
        var wts = new FakeWts { Sessions = { [3] = SidOne } };

        var result = Launcher(wts, trusted: false).Launch(3, SidOne, "scan");

        Assert.Equal(NotStarted.UntrustedImage, result.Reason);
        Assert.Empty(wts.Starts);
    }

    [Fact]
    public void The_found_session_reports_the_logon_time()
    {
        var wts = new FakeWts { Sessions = { [3] = SidOne } };

        var session = Launcher(wts).FindSession(SidOne);

        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), session?.LogonTime);
    }

    [Theory]
    [InlineData("PATH=C:\\Windows", 0)]
    [InlineData("DOTNET_STARTUP_HOOKS=C:\\x.dll", 1)]
    [InlineData("CORECLR_ENABLE_PROFILING=1", 1)]
    [InlineData("=C:=C:\\Users", 0)]
    public void The_environment_check_names_runtime_load_variables(string entry, int blocked)
    {
        Assert.Equal(blocked, EnvironmentNames.Blocked([entry, "TEMP=C:\\t"]).Count);
    }
}
