using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

/// <summary>The elevated worker blocks the app's own data folders without ever touching <c>AppPaths</c>, whose
/// static initialiser follows the user-writable pointer file and creates folders as administrator.</summary>
public sealed class CustomWorkerOwnDataTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uu-ownroots-" + Guid.NewGuid().ToString("N"));

    public CustomWorkerOwnDataTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string Folder(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void The_roots_are_the_default_folders_the_portable_folder_and_the_pointer_target()
    {
        var roaming = Folder("roaming");
        var local = Folder("local");
        var app = Folder("app");
        Directory.CreateDirectory(Path.Combine(roaming, "UltimateUpdater"));
        File.WriteAllText(Path.Combine(roaming, "UltimateUpdater", "datapath.txt"), @"  D:\Moved\UltimateUpdater " + "\r\n");
        File.WriteAllText(Path.Combine(app, "datapath.txt"), @"E:\Portable\UltimateUpdater");

        var roots = CustomOwnDataRoots.Read(roaming, local, app);

        Assert.Contains(Path.Combine(roaming, "UltimateUpdater"), roots);
        Assert.Contains(Path.Combine(local, "UltimateUpdater"), roots);
        Assert.Contains(Path.Combine(app, "data"), roots);
        Assert.Contains(@"D:\Moved\UltimateUpdater", roots);
        Assert.Contains(@"E:\Portable\UltimateUpdater", roots);
    }

    [Fact]
    public void Reading_creates_nothing()
    {
        var roaming = Path.Combine(_root, "absent-roaming");
        var local = Path.Combine(_root, "absent-local");
        var app = Path.Combine(_root, "absent-app");

        var roots = CustomOwnDataRoots.Read(roaming, local, app);

        Assert.Equal(3, roots.Count);
        Assert.False(Directory.Exists(roaming));
        Assert.False(Directory.Exists(local));
        Assert.False(Directory.Exists(app));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\folder")]
    public void An_empty_or_relative_pointer_is_ignored(string content)
    {
        var pointer = Path.Combine(_root, "datapath.txt");
        File.WriteAllText(pointer, content);

        Assert.Null(CustomOwnDataRoots.ReadPointer(pointer));
    }

    [Fact]
    public void A_missing_oversized_or_unreadable_pointer_is_ignored()
    {
        Assert.Null(CustomOwnDataRoots.ReadPointer(Path.Combine(_root, "none.txt")));
        Assert.Null(CustomOwnDataRoots.ReadPointer(_root));

        var big = Path.Combine(_root, "big.txt");
        File.WriteAllText(big, @"D:\" + new string('x', 200 * 1024));
        Assert.Null(CustomOwnDataRoots.ReadPointer(big));
    }

    [Fact]
    public void The_worker_probe_never_touches_AppPaths_for_Check_or_its_own_folders()
    {
        var probe = new CustomPathProbe(workerMode: true, Folder("roaming"), Folder("local"), Folder("app"));
        var source = Folder("source");
        var task = new CustomCleanupTask
        {
            Id = Guid.NewGuid(), Name = "t", SourceFolder = source, Action = CustomTaskAction.Delete, RunElevated = true,
        };
        var payload = JsonSerializer.SerializeToElement(task,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var before = AppPaths.AccessCount;

        _ = probe.GetFolder(CustomProtectedFolder.AppData);
        _ = probe.GetFolder(CustomProtectedFolder.AppLocalData);
        var roots = probe.GetOwnDataRoots();
        _ = CustomCleanupPathValidator.BlockedRoots(probe, Path.GetPathRoot(source)!);
        _ = CustomTaskWorker.Check(payload, probe);

        Assert.Equal(before, AppPaths.AccessCount);
        Assert.Contains(roots, root => root.EndsWith(Path.Combine("UltimateUpdater"), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_worker_probe_still_blocks_the_default_data_folders()
    {
        var roamingRoot = Folder("roaming");
        var probe = new CustomPathProbe(workerMode: true, roamingRoot, Folder("local"), Folder("app"));
        var roaming = Path.Combine(roamingRoot, "UltimateUpdater", "logs");
        Directory.CreateDirectory(roaming);

        Assert.Contains(Path.Combine(roamingRoot, "UltimateUpdater"), probe.GetOwnDataRoots());

        var verdict = CustomCleanupPathValidator.Validate(roaming, CustomPathRole.Source,
            CustomTaskFilterKind.All, CustomTaskAction.Delete, probe, runElevated: true);

        Assert.False(verdict.Allowed);
    }
}
