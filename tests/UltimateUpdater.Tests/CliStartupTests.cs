using UltimateUpdater.Services.Cli;

namespace UltimateUpdater.Tests;

/// <summary>What the command line does before any service exists.</summary>
public class CliStartupTests
{
    [Fact]
    public void The_working_directory_becomes_the_system_folder()
    {
        string? set = null;

        CliStartup.EnterSafeWorkingDirectory(path => set = path);

        Assert.Equal(Environment.SystemDirectory, set);
        Assert.True(Directory.Exists(set));
    }

    [Fact]
    public void A_refused_change_does_not_stop_the_run()
    {
        CliStartup.EnterSafeWorkingDirectory(_ => throw new UnauthorizedAccessException("denied"));
        CliStartup.EnterSafeWorkingDirectory(_ => throw new IOException("gone"));
    }
}
