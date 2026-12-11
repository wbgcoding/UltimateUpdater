using System.IO;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Processes;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The old .NET versions row: what the scan lists and that a clean removes exactly the ticked, still superseded setups.</summary>
public sealed class CleanupOldDotnetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uu-dotnet-" + Guid.NewGuid().ToString("N"));
    private readonly string _dotnet;

    public CleanupOldDotnetTests()
    {
        _dotnet = Path.Combine(_root, "dotnet");
        Directory.CreateDirectory(_dotnet);
        File.WriteAllText(Path.Combine(_dotnet, "dotnet.exe"), "x");
        Sdk("8.0.100", 100_000);
        Sdk("8.0.101", 50_000);
        Sdk("8.0.204", 20_000);
        ElevationService.IsElevatedForTest.Value = false;
    }

    public void Dispose()
    {
        ElevationService.IsElevatedForTest.Value = null;
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    private void Sdk(string version, int bytes)
    {
        var folder = Path.Combine(_dotnet, "sdk", version);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "x.dll"), new byte[bytes]);
    }

    private static readonly CleanupTarget Target = CleanupCatalog.Build().Single(t => t.Kind == CleanupKind.OldDotnetVersions);

    private static string SdkListing(params string[] versions) =>
        string.Join('\n', versions.Select(v => $@"{v} [{{ROOT}}\sdk]"));

    private sealed class Rig
    {
        public readonly List<string> UninstalledNames = [];
        public int UninstallCalls;
        public Func<InstalledProgramEntry, UninstallOutcome> Outcome = _ => UninstallOutcome.Removed;
        public Action<InstalledProgramEntry>? OnRemoved;
    }

    private CleanupService ServiceWith(Rig rig, params string[] versions)
    {
        var service = new CleanupService(new LoggingService())
        {
            DotnetRoots = () => [new DotnetRoot(_dotnet, "x64")],
            DotnetHostResolver = root => Path.Combine(root.Folder, "dotnet.exe"),
            MachinePrograms = () =>
            [
                .. versions.Select(v => new InstalledProgramEntry
                {
                    Key = @"HKLM\Uninstall\sdk-" + v, Name = $"Microsoft .NET SDK {v} (x64)", UninstallString = @"C:\setup.exe /uninstall",
                }),
            ],
            DotnetUninstaller = (entries, onUpdate, token) =>
            {
                rig.UninstallCalls++;
                var results = new List<UninstallEntryResult>();
                foreach (var entry in entries)
                {
                    rig.UninstalledNames.Add(entry.Name);
                    var outcome = rig.Outcome(entry);
                    if (outcome == UninstallOutcome.Removed)
                        rig.OnRemoved?.Invoke(entry);

                    results.Add(new UninstallEntryResult(entry, outcome, outcome == UninstallOutcome.Failed ? "refused" : null));
                }

                return Task.FromResult<IReadOnlyList<UninstallEntryResult>>(results);
            },
        };
        service.ToolRunner = (exe, args, timeout, token, _) =>
        {
            var output = args[0] == "--list-sdks" ? SdkListing(versions).Replace("{ROOT}", _dotnet) : string.Empty;
            return Task.FromResult(new ProcessResult(0, output, string.Empty));
        };
        return service;
    }

    private string FolderOf(string version) => Path.Combine(_dotnet, "sdk", version);

    [Fact]
    public void The_row_is_off_by_default_considered_and_never_unattended()
    {
        Assert.False(Target.DefaultEnabled);
        Assert.False(Target.NeedsElevation);
        Assert.Equal(CleanupRiskLevel.Considered, Target.RiskLevel);
        Assert.False(CleanupHeadlessRules.AllowsUnattended(Target));
        Assert.Equal(CleanupGroupKey.ProgramsAndLeftovers, CleanupGroups.For(Target));
    }

    [Fact]
    public async Task The_scan_lists_each_superseded_setup_with_its_folder_size()
    {
        var service = ServiceWith(new Rig(), "8.0.100", "8.0.101", "8.0.204");

        var scan = await service.ScanAsync(Target, CancellationToken.None);

        var entry = Assert.Single(scan.Entries!);
        Assert.Equal(FolderOf("8.0.100"), entry.Path);
        Assert.Equal("Microsoft .NET SDK 8.0.100 (x64)", entry.DisplayName);
        var onDisk = TestSizes.AllocatedUnder(FolderOf("8.0.100"));
        Assert.True(onDisk > 0);
        Assert.Equal(onDisk, entry.Bytes);
        Assert.Equal(onDisk, scan.Bytes);
    }

    [Fact]
    public async Task A_setup_without_a_registered_uninstall_entry_is_not_listed()
    {
        var service = ServiceWith(new Rig(), "8.0.101", "8.0.204");

        var scan = await service.ScanAsync(Target, CancellationToken.None);

        Assert.Empty(scan.Entries!);
    }

    [Fact]
    public async Task Nothing_confirmed_removes_nothing()
    {
        var rig = new Rig();
        var service = ServiceWith(rig, "8.0.100", "8.0.101");

        var none = await service.CleanAsync(Target, null, CancellationToken.None, confirmedEntryPaths: null);
        var empty = await service.CleanAsync(Target, null, CancellationToken.None, confirmedEntryPaths: []);

        Assert.Equal(0, rig.UninstallCalls);
        Assert.Equal(0, none.DeletedFiles + empty.DeletedFiles);
        Assert.False(none.Failed || empty.Failed);
    }

    [Fact]
    public async Task Only_a_confirmed_and_still_superseded_setup_is_removed()
    {
        var rig = new Rig();
        var service = ServiceWith(rig, "8.0.100", "8.0.101");
        string[] confirmed = [FolderOf("8.0.100"), FolderOf("8.0.101"), Path.Combine(_root, "elsewhere")];

        var outcome = await service.CleanAsync(Target, null, CancellationToken.None, confirmedEntryPaths: confirmed);

        Assert.Equal(["Microsoft .NET SDK 8.0.100 (x64)"], rig.UninstalledNames);
        Assert.Equal(1, outcome.DeletedFiles);
        Assert.Equal(0, outcome.SkippedFiles);
    }

    [Fact]
    public async Task The_freed_figure_is_what_the_folder_lost()
    {
        var rig = new Rig { OnRemoved = _ => Directory.Delete(FolderOf("8.0.100"), recursive: true) };
        var service = ServiceWith(rig, "8.0.100", "8.0.101");
        var onDisk = TestSizes.AllocatedUnder(FolderOf("8.0.100"));
        Assert.True(onDisk > 0);

        var outcome = await service.CleanAsync(Target, null, CancellationToken.None, confirmedEntryPaths: [FolderOf("8.0.100")]);

        Assert.Equal(onDisk, outcome.FreedBytes);
        Assert.Equal(1, outcome.DeletedFiles);
    }

    [Fact]
    public async Task A_removal_that_leaves_the_folder_frees_nothing_and_a_refused_one_is_counted_skipped()
    {
        var rig = new Rig();
        var service = ServiceWith(rig, "8.0.100", "8.0.101");

        var done = await service.CleanAsync(Target, null, CancellationToken.None, confirmedEntryPaths: [FolderOf("8.0.100")]);
        Assert.Equal(0, done.FreedBytes);

        rig.Outcome = _ => UninstallOutcome.Failed;
        var failed = await service.CleanAsync(Target, null, CancellationToken.None, confirmedEntryPaths: [FolderOf("8.0.100")]);

        Assert.Equal(0, failed.DeletedFiles);
        Assert.Equal(1, failed.SkippedFiles);
    }

    [Fact]
    public async Task An_elevated_process_starts_no_setup()
    {
        var rig = new Rig();
        var service = ServiceWith(rig, "8.0.100", "8.0.101");
        ElevationService.IsElevatedForTest.Value = true;

        var outcome = await service.CleanAsync(Target, null, CancellationToken.None, confirmedEntryPaths: [FolderOf("8.0.100")]);

        Assert.Equal(0, rig.UninstallCalls);
        Assert.True(outcome.Failed);
    }

    [Fact]
    public async Task The_unelevated_run_keeps_the_newest_even_when_it_is_confirmed()
    {
        var rig = new Rig();
        var service = ServiceWith(rig, "8.0.100", "8.0.101");

        await service.CleanAsync(Target, null, CancellationToken.None, confirmedEntryPaths: [FolderOf("8.0.101")]);

        Assert.Equal(0, rig.UninstallCalls);
    }
}
