namespace UltimateUpdater.Tests;

public class TestDataIsolationTests
{
    [Fact]
    public void App_data_and_local_paths_use_the_process_temp_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "uu-tests-" + Environment.ProcessId + "-");
        var realRoaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UltimateUpdater");
        var realLocal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UltimateUpdater");

        Assert.StartsWith(root, AppPaths.DataDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(AppPaths.DataDirectory, AppPaths.LocalDirectory);
        Assert.False(string.Equals(realRoaming, AppPaths.DataDirectory, StringComparison.OrdinalIgnoreCase));
        Assert.False(string.Equals(realLocal, AppPaths.LocalDirectory, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Path.Combine(AppPaths.DataDirectory, "Quarantine"), UltimateUpdater.Services.Uninstall.QuarantineStore.UserRoot());
        Assert.True(Directory.Exists(AppPaths.DataDirectory));
    }
}
