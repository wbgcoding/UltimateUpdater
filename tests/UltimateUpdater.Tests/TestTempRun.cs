namespace UltimateUpdater.Tests;

/// <summary>
/// One scratch root for the scratch folders a test run creates. <see cref="Shared"/> is made on first use and
/// removed when the test process exits, so a full run leaves no folder behind in the user's temp folder. A test
/// that needs a folder asks <see cref="CreateSubdirectory"/> instead of <c>Directory.CreateTempSubdirectory</c>.
/// </summary>
internal sealed class TestTempRun : IDisposable
{
    /// <summary>The run-wide root, removed at process exit (best effort: a file still locked then is not worth a failed run).</summary>
    public static TestTempRun Shared { get; } = CreateShared();

    public TestTempRun()
    {
        Root = Directory.CreateTempSubdirectory("wu-test-run-").FullName;
    }

    /// <summary>The folder every subdirectory of this run lives in.</summary>
    public string Root { get; }

    /// <summary>A fresh, empty folder named after <paramref name="prefix"/>, below <see cref="Root"/>.</summary>
    public string CreateSubdirectory(string prefix) =>
        Directory.CreateDirectory(Path.Combine(Root, prefix + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Shortcut for the shared run.</summary>
    public static string Create(string prefix) => Shared.CreateSubdirectory(prefix);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup only; a locked file here would not make the run's own result wrong.
        }
    }

    private static TestTempRun CreateShared()
    {
        var run = new TestTempRun();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => run.Dispose();
        return run;
    }
}
