using System.IO;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Gradle's downloaded distributions: whole hash folders or nothing, and nothing while a daemon runs.</summary>
public partial class CleanupDeveloperCacheTests
{
    private string Distributions => Path.Combine(_profile, ".gradle", "wrapper", "dists");

    private string Distribution(string hash, TimeSpan jarAge, TimeSpan markerAge)
    {
        var folder = Path.Combine(Distributions, "gradle-8.5-bin", hash);
        AgedFile(Path.Combine(folder, "gradle-8.5", "lib"), "gradle-core.jar", jarAge, 800);
        AgedFile(folder, "gradle-8.5-bin.zip.ok", markerAge, 10);
        return folder;
    }

    [Fact]
    public async Task A_distribution_goes_whole_or_stays_whole()
    {
        var old = TimeSpan.FromDays(60);
        var allOld = Distribution("aaaa", old, old);
        // The jars are old but the marker is recent: taking the jars alone would leave a distribution that looks complete.
        var markerRecent = Distribution("bbbb", old, TimeSpan.FromDays(2));
        var jarRecent = Distribution("cccc", TimeSpan.FromDays(2), old);
        GradleDistributions.DaemonRunningForTest.Value = false;
        try
        {
            var service = ServiceWith(new FakeTool(), null);
            var row = ExtraRow();

            var scan = await service.ScanAsync(row, CancellationToken.None);
            await service.CleanAsync(row, progress: null, CancellationToken.None);

            Assert.Empty(Directory.GetFiles(allOld, "*", SearchOption.AllDirectories));
            Assert.True(File.Exists(Path.Combine(markerRecent, "gradle-8.5", "lib", "gradle-core.jar")));
            Assert.True(File.Exists(Path.Combine(markerRecent, "gradle-8.5-bin.zip.ok")));
            Assert.True(File.Exists(Path.Combine(jarRecent, "gradle-8.5", "lib", "gradle-core.jar")));
            Assert.True(File.Exists(Path.Combine(jarRecent, "gradle-8.5-bin.zip.ok")));
            Assert.Equal(2, scan.Files);
        }
        finally
        {
            GradleDistributions.DaemonRunningForTest.Value = null;
        }
    }

    [Fact]
    public async Task No_distribution_is_touched_while_a_gradle_daemon_runs()
    {
        var old = TimeSpan.FromDays(60);
        var folder = Distribution("aaaa", old, old);
        GradleDistributions.DaemonRunningForTest.Value = true;
        try
        {
            var service = ServiceWith(new FakeTool(), null);
            var row = ExtraRow();

            var scan = await service.ScanAsync(row, CancellationToken.None);
            await service.CleanAsync(row, progress: null, CancellationToken.None);

            Assert.True(File.Exists(Path.Combine(folder, "gradle-8.5", "lib", "gradle-core.jar")));
            Assert.True(File.Exists(Path.Combine(folder, "gradle-8.5-bin.zip.ok")));
            Assert.Equal(0, scan.Files);
        }
        finally
        {
            GradleDistributions.DaemonRunningForTest.Value = null;
        }
    }

    [Fact]
    public async Task An_old_distribution_whose_version_logged_a_daemon_recently_is_kept()
    {
        var old = TimeSpan.FromDays(60);
        var inUse = Distribution("aaaa", old, old);
        var other = Path.Combine(Distributions, "gradle-7.0-all", "dddd");
        AgedFile(Path.Combine(other, "gradle-7.0", "lib"), "gradle-core.jar", old, 800);
        AgedFile(other, "gradle-7.0-all.zip.ok", old, 10);

        // The daemon of 8.5 logged yesterday (no process of that number runs); the one of 7.0 stopped long ago.
        var gradleHome = Path.Combine(_profile, ".gradle");
        AgedFile(Path.Combine(gradleHome, "daemon", "8.5"), "daemon-2147483000.out.log", TimeSpan.FromDays(1), 10);
        AgedFile(Path.Combine(gradleHome, "daemon", "7.0"), "daemon-2147482000.out.log", old, 10);

        GradleDistributions.DaemonRunningForTest.Value = false;
        try
        {
            var service = ServiceWith(new FakeTool(), null);
            var row = ExtraRow();

            await service.CleanAsync(row, progress: null, CancellationToken.None);

            Assert.True(File.Exists(Path.Combine(inUse, "gradle-8.5", "lib", "gradle-core.jar")));
            Assert.True(File.Exists(Path.Combine(inUse, "gradle-8.5-bin.zip.ok")));
            Assert.Empty(Directory.GetFiles(other, "*", SearchOption.AllDirectories));
        }
        finally
        {
            GradleDistributions.DaemonRunningForTest.Value = null;
        }
    }

    [Theory]
    [InlineData("gradle-8.5-bin", "8.5")]
    [InlineData("gradle-8.5-all", "8.5")]
    [InlineData("gradle-8.6-rc-1-bin", "8.6-rc-1")]
    [InlineData("custom-dist", "custom-dist")]
    public void The_version_of_a_distribution_folder_is_read_from_its_name(string folder, string version) =>
        Assert.Equal(version, GradleDistributions.VersionOfDistribution(folder));

    [Fact]
    public void A_daemon_log_of_a_process_that_is_not_running_does_not_count()
    {
        var gradleHome = Path.Combine(_profile, ".gradle");
        AgedFile(Path.Combine(gradleHome, "daemon", "8.5"), "daemon-2147483000.out.log", TimeSpan.FromDays(1), 10);

        Assert.False(GradleDistributions.DaemonRunning(gradleHome));
    }

    [Fact]
    public void A_daemon_log_naming_a_process_that_is_no_java_runtime_does_not_count()
    {
        var gradleHome = Path.Combine(_profile, ".gradle");
        var javaPid = System.Diagnostics.Process.GetCurrentProcess().Id;

        // The test host is no Java runtime, so its own number must not count as a daemon.
        AgedFile(Path.Combine(gradleHome, "daemon", "8.5"), $"daemon-{javaPid}.out.log", TimeSpan.FromDays(1), 10);
        Assert.False(GradleDistributions.DaemonRunning(gradleHome));
    }
}
