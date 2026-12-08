using UltimateUpdater.Services.Sources.Windows;

namespace UltimateUpdater.Tests;

/// <summary>The elevated worker reads winget through its verified CLI only: the PowerShell module path would import from a user-writable folder.</summary>
public class WingetModuleFallbackTests
{
    [Fact]
    public async Task The_winget_module_fallback_never_runs_in_the_elevated_worker()
    {
        var started = false;
        ProcessRunner.ChildFactoryForTest.Value = () =>
        {
            started = true;
            throw new InvalidOperationException("no process may start");
        };
        try
        {
            var source = new WingetSource(new LoggingService()) { RunsInElevatedWorker = true };

            Assert.Null(await source.ScanViaModuleAsync(CancellationToken.None));
            Assert.False(started);
        }
        finally
        {
            ProcessRunner.ChildFactoryForTest.Value = null;
        }
    }
}
