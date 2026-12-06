namespace UltimateUpdater.Tests;

/// <summary>
/// One scratch root for the scratch folders a test run creates. <see cref="Shared"/> is made on first use and
/// removed after the last test, before the run is reported finished (<see cref="TestRunFramework"/>), with the
/// process exit as a fallback, so a full run leaves no folder behind in the user's temp folder. A test that
/// needs a folder asks <see cref="CreateSubdirectory"/> instead of <c>Directory.CreateTempSubdirectory</c>.
/// </summary>
internal sealed class TestTempRun : IDisposable
{
    private static readonly Lazy<TestTempRun> SharedRun = new(CreateShared);

    /// <summary>The run-wide root, removed when the run ends (best effort: a file still locked then is not worth a failed run).</summary>
    public static TestTempRun Shared => SharedRun.Value;

    private readonly object _gate = new();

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

    /// <summary>Removes the run-wide root now when a test made one; called once every test is done.</summary>
    public static void DisposeShared()
    {
        if (SharedRun.IsValueCreated)
            SharedRun.Value.Dispose();
    }

    public void Dispose()
    {
        // The end of the run and the process exit both call this, at the same moment: the second caller waits for
        // the first, so the process does not end halfway through the delete.
        lock (_gate)
        {
            // A background save of a finished test can still hold a file, or put its folder back; a few short
            // retries cover that. The root stays only when something holds it for longer than that.
            for (var attempt = 0; attempt < 20 && Directory.Exists(Root); attempt++)
            {
                try
                {
                    Directory.Delete(Root, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup only; a locked file here would not make the run's own result wrong.
                    Thread.Sleep(250);
                }
            }

            if (Directory.Exists(Root))
                RemoveAfterExit(Root);
        }
    }

    /// <summary>The last resort for a root something still holds: a hidden shell removes it a moment later, once the
    /// test process is gone and whatever held it with it. The shell's own folder removal drops a junction without
    /// following it.</summary>
    private static void RemoveAfterExit(string root)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            };
            start.ArgumentList.Add("/d");
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add($"ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{root}\" & ping -n 6 127.0.0.1 >nul & rmdir /s /q \"{root}\"");
            System.Diagnostics.Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // No shell to hand it to: the folder stays, which is only untidy.
        }
    }

    private static TestTempRun CreateShared()
    {
        var run = new TestTempRun();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => run.Dispose();
        return run;
    }
}
