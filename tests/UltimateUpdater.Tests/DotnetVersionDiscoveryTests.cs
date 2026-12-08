using System.IO;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Processes;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>Which .NET installations are offered for removal: only the ones a newer patch of the same series replaced.</summary>
public class DotnetVersionDiscoveryTests
{
    private static readonly DotnetRoot Root = new(@"C:\Program Files\dotnet", "x64");

    private static DotnetInstall Sdk(string version, string arch = "x64") =>
        new(DotnetComponent.Sdk, version, arch, $@"C:\Program Files\dotnet\sdk\{version}");

    private static DotnetInstall Runtime(string version, string arch = "x64", DotnetComponent kind = DotnetComponent.Runtime) =>
        new(kind, version, arch, $@"C:\Program Files\dotnet\shared\{kind}\{version}");

    private static InstalledProgramEntry Program(string name, UninstallScope scope = UninstallScope.Machine) =>
        new() { Key = @"HKLM\Uninstall\" + name, Name = name, UninstallString = @"C:\setup.exe /uninstall", Scope = scope };

    private static List<InstalledProgramEntry> ProgramsFor(params DotnetInstall[] installs) =>
        installs.Select(i => Program(NameOf(i))).ToList();

    private static string NameOf(DotnetInstall i) => i.Component switch
    {
        DotnetComponent.Sdk => $"Microsoft .NET SDK {i.Version} ({i.Architecture})",
        DotnetComponent.Runtime => $"Microsoft .NET Runtime - {i.Version} ({i.Architecture})",
        DotnetComponent.AspNetCoreRuntime => $"Microsoft ASP.NET Core {i.Version} - Shared Framework ({i.Architecture})",
        _ => $"Microsoft Windows Desktop Runtime - {i.Version} ({i.Architecture})",
    };

    [Fact]
    public void Only_superseded_patches_of_the_same_band_are_offered()
    {
        DotnetInstall[] installed =
        [
            Sdk("8.0.100"), Sdk("8.0.101"), Sdk("8.0.204"), Sdk("9.0.100"),
            Runtime("8.0.1"), Runtime("8.0.3"), Runtime("9.0.0"),
            Runtime("8.0.1", kind: DotnetComponent.AspNetCoreRuntime), Runtime("8.0.3", kind: DotnetComponent.AspNetCoreRuntime),
            Runtime("8.0.2", kind: DotnetComponent.WindowsDesktopRuntime),
            Runtime("8.0.3", "x86"),
        ];

        var offered = DotnetVersionDiscovery.FindSuperseded(installed, ProgramsFor(installed))
            .Select(c => (c.Install.Component, c.Install.Version)).ToList();

        Assert.Equal(
            [
                (DotnetComponent.Sdk, "8.0.100"),
                (DotnetComponent.Runtime, "8.0.1"),
                (DotnetComponent.AspNetCoreRuntime, "8.0.1"),
            ],
            offered.OrderBy(o => o.Component).ToList());
        Assert.DoesNotContain((DotnetComponent.Sdk, "8.0.101"), offered);
        Assert.DoesNotContain((DotnetComponent.Sdk, "8.0.204"), offered);
    }

    [Fact]
    public void The_newest_of_each_band_is_never_offered()
    {
        DotnetInstall[] installed = [Sdk("8.0.100"), Runtime("8.0.1"), Runtime("9.0.0-preview.3.24172.9")];

        Assert.Empty(DotnetVersionDiscovery.FindSuperseded(installed, ProgramsFor(installed)));
    }

    [Fact]
    public void A_release_supersedes_its_own_preview_but_never_the_other_way()
    {
        DotnetInstall[] installed = [Sdk("9.0.100-preview.1.24101.2"), Sdk("9.0.100"), Sdk("9.0.100-rc.2.24474.11")];

        var offered = DotnetVersionDiscovery.FindSuperseded(installed, ProgramsFor(installed))
            .Select(c => c.Install.Version).ToList();

        Assert.Equal(["9.0.100-rc.2.24474.11", "9.0.100-preview.1.24101.2"], offered);
    }

    [Fact]
    public void Visual_Studio_owned_entries_are_never_offered()
    {
        DotnetInstall[] installed = [Sdk("8.0.100"), Sdk("8.0.101")];
        InstalledProgramEntry[] programs =
        [
            Program("Microsoft .NET SDK 8.0.100 (x64) from Visual Studio"),
            Program("Microsoft .NET SDK 8.0.101 (x64)"),
        ];

        Assert.Empty(DotnetVersionDiscovery.FindSuperseded(installed, programs));
    }

    [Fact]
    public void An_installation_without_exactly_one_machine_wide_entry_is_left_alone()
    {
        DotnetInstall[] installed = [Sdk("8.0.100"), Sdk("8.0.101"), Runtime("8.0.1"), Runtime("8.0.2")];
        InstalledProgramEntry[] programs =
        [
            Program("Microsoft .NET SDK 8.0.100 (x64)"),
            Program("Microsoft .NET SDK 8.0.100 (x64)") with { Key = @"HKLM\Uninstall\second" },
            Program("Microsoft .NET Runtime - 8.0.1 (x64)", UninstallScope.User),
        ];

        Assert.Empty(DotnetVersionDiscovery.FindSuperseded(installed, programs));
    }

    [Fact]
    public void The_entry_must_name_the_exact_version_and_architecture()
    {
        DotnetInstall[] installed = [Sdk("8.0.100"), Sdk("8.0.101")];
        InstalledProgramEntry[] programs =
        [
            Program("Microsoft .NET SDK 8.0.1000 (x64)"),
            Program("Microsoft .NET SDK 8.0.100 (x86)"),
            Program("Microsoft .NET SDK 8.0.100 (x64) and more"),
        ];

        Assert.Empty(DotnetVersionDiscovery.FindSuperseded(installed, programs));
    }

    [Fact]
    public void An_entry_without_an_uninstall_command_is_not_matched()
    {
        DotnetInstall[] installed = [Sdk("8.0.100"), Sdk("8.0.101")];
        var entry = Program("Microsoft .NET SDK 8.0.100 (x64)") with { UninstallString = string.Empty };

        Assert.Empty(DotnetVersionDiscovery.FindSuperseded(installed, [entry]));
    }

    [Fact]
    public void The_listing_is_read_by_the_roots_own_folders_never_by_the_printed_path()
    {
        const string sdks = """
            8.0.100 [C:\Program Files\dotnet\sdk]
            8.0.101 [D:\elsewhere\sdk]
            not-a-version [C:\Program Files\dotnet\sdk]
            8.0.1\..\..\x [C:\Program Files\dotnet\sdk]
            """;

        var installs = DotnetVersionDiscovery.ParseSdks(sdks, Root);

        var only = Assert.Single(installs);
        Assert.Equal(@"C:\Program Files\dotnet\sdk\8.0.100", only.Folder);

        const string runtimes = """
            Microsoft.NETCore.App 8.0.1 [C:\Program Files\dotnet\shared\Microsoft.NETCore.App]
            Microsoft.AspNetCore.App 8.0.1 [C:\Program Files\dotnet\shared\Microsoft.AspNetCore.App]
            Microsoft.WindowsDesktop.App 8.0.1 [C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App]
            Evil.App 8.0.1 [C:\Program Files\dotnet\shared\Evil.App]
            Microsoft.NETCore.App 8.0.2 [C:\Windows\shared\Microsoft.NETCore.App]
            """;

        var found = DotnetVersionDiscovery.ParseRuntimes(runtimes, Root);

        Assert.Equal(
            [DotnetComponent.Runtime, DotnetComponent.AspNetCoreRuntime, DotnetComponent.WindowsDesktopRuntime],
            found.Select(f => f.Component));
        Assert.All(found, f => Assert.StartsWith(@"C:\Program Files\dotnet\shared\", f.Folder));
    }

    [Fact]
    public async Task Dotnet_is_run_by_absolute_path_with_the_two_list_arguments_only()
    {
        var calls = new List<(string Exe, string[] Args)>();
        Task<ProcessResult> Runner(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token)
        {
            calls.Add((exe, [.. args]));
            return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
        }

        await DotnetVersionDiscovery.ListAsync(
            [Root, new DotnetRoot(@"C:\Program Files (x86)\dotnet", "x86")], Runner,
            r => Path.Combine(r.Folder, "dotnet.exe"), CancellationToken.None);

        Assert.Equal(4, calls.Count);
        Assert.All(calls, c => Assert.True(Path.IsPathFullyQualified(c.Exe)));
        Assert.All(calls, c => Assert.EndsWith("dotnet.exe", c.Exe));
        Assert.Equal(["--list-sdks", "--list-runtimes", "--list-sdks", "--list-runtimes"], calls.Select(c => c.Args.Single()));
    }

    [Fact]
    public async Task A_root_without_a_usable_host_is_not_run()
    {
        var calls = 0;
        Task<ProcessResult> Runner(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token)
        {
            calls++;
            return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
        }

        var result = await DotnetVersionDiscovery.ListAsync([Root], Runner, _ => null, CancellationToken.None);

        Assert.Empty(result);
        Assert.Equal(0, calls);
        Assert.Null(DotnetVersionDiscovery.HostOf(new DotnetRoot(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), "x64")));
    }

    [Fact]
    public async Task A_failing_or_timed_out_listing_gives_nothing()
    {
        Task<ProcessResult> Failing(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token) =>
            Task.FromResult(new ProcessResult(1, "8.0.100 [C:\\Program Files\\dotnet\\sdk]", string.Empty));

        Task<ProcessResult> TimedOut(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token) =>
            Task.FromResult(new ProcessResult(0, "8.0.100 [C:\\Program Files\\dotnet\\sdk]", string.Empty) { TimedOut = true });

        Assert.Empty(await DotnetVersionDiscovery.ListAsync([Root], Failing, r => "x", CancellationToken.None));
        Assert.Empty(await DotnetVersionDiscovery.ListAsync([Root], TimedOut, r => "x", CancellationToken.None));
    }

    [Theory]
    [InlineData("8.0.100", "8.0.99", 1)]
    [InlineData("8.0.100", "8.0.100-preview.1", 1)]
    [InlineData("9.0.0-rc.2.1", "9.0.0-rc.10.1", -1)]
    [InlineData("9.0.0-preview.7", "9.0.0-rc.1", -1)]
    [InlineData("10.0.0", "9.9.9", 1)]
    [InlineData("8.0.1", "8.0.1", 0)]
    public void Versions_compare_by_number_then_release_then_preview(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(DotnetVersionDiscovery.VersionComparer.Instance.Compare(left, right)));
}
