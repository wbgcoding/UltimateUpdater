namespace UltimateUpdater.Tests;

/// <summary>
/// The install tests' scratch folders live under one run root that goes away with the run, instead of piling up
/// in the user's temp folder.
/// </summary>
[Trait("Layer", "Integration")]
public class TestTempRunTests
{
    [Fact]
    public void Folders_live_below_one_root_that_disposing_removes_completely()
    {
        string root;
        string first;
        string second;
        using (var run = new TestTempRun())
        {
            root = run.Root;
            first = run.CreateSubdirectory("wu-install-test-");
            second = run.CreateSubdirectory("wu-install-test-");
            File.WriteAllText(Path.Combine(first, "settings.json"), "{}");

            Assert.NotEqual(first, second);
            Assert.StartsWith(root + Path.DirectorySeparatorChar, first, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(root + Path.DirectorySeparatorChar, second, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(Directory.Exists(root));
    }

    /// <summary>The six install test files used to create their folders straight in the temp folder, where nothing
    /// removed them: every full run left hundreds behind. They ask <see cref="TestTempRun"/> now.</summary>
    [Theory]
    [InlineData("InstallQueueTests.cs")]
    [InlineData("InstallQueueRaceTests.cs")]
    [InlineData("InstallQueueStopGapTests.cs")]
    [InlineData("InstallQueueAttemptTests.cs")]
    [InlineData("InstallProgressLoadTests.cs")]
    [InlineData("InstallPreflightTests.cs")]
    public void An_install_test_file_creates_no_scratch_folder_outside_the_run_root(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UltimateUpdater.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);

        var source = File.ReadAllText(Path.Combine(directory!.FullName, "tests", "UltimateUpdater.Tests", fileName));

        Assert.DoesNotContain("CreateTempSubdirectory(", source, StringComparison.Ordinal);
    }
}
