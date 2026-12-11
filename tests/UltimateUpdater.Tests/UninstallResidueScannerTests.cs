using UltimateUpdater.Services.Startup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The check after a removal: which services, tasks and autostart entries still start a file of the removed program.</summary>
public class UninstallResidueScannerTests
{
    private sealed class Inventory : IStartupInventory
    {
        public List<StartupEntry> Apps { get; } = [];
        public List<StartupEntry> Services { get; } = [];
        public List<StartupEntry> Tasks { get; } = [];
        public Exception? Fails { get; set; }
        public Exception? AppsFail { get; set; }

        public Task<IReadOnlyList<StartupEntry>> ReadAppsAsync(CancellationToken cancellationToken) =>
            AppsFail is not null ? throw AppsFail : Read(Apps);

        public Task<IReadOnlyList<StartupEntry>> ReadServicesAsync(CancellationToken cancellationToken) => Read(Services);

        public Task<IReadOnlyList<StartupEntry>> ReadTasksAsync(CancellationToken cancellationToken) => Read(Tasks);

        private Task<IReadOnlyList<StartupEntry>> Read(List<StartupEntry> list) =>
            Fails is not null ? throw Fails : Task.FromResult<IReadOnlyList<StartupEntry>>([.. list]);
    }

    private static StartupEntry Entry(StartupKind kind, string name, string? path, bool enabled = true) => new()
    {
        Kind = kind,
        Location = kind switch { StartupKind.Service => StartupLocation.Service, StartupKind.Task => StartupLocation.Task, _ => StartupLocation.RunUser },
        Scope = StartupScope.User,
        Name = name,
        DisplayName = name,
        ExecutablePath = path,
        Enabled = enabled,
    };

    private static InstalledProgramEntry Program(string name, string location) => new()
    {
        Key = $@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{name}",
        Name = name,
        InstallLocation = location,
    };

    private static UninstallResidueScanner Scanner(Inventory inventory) => new(inventory, new LoggingService(_ => { }));

    [Fact]
    public async Task An_item_inside_the_removed_install_folder_is_found()
    {
        var inventory = new Inventory();
        inventory.Apps.Add(Entry(StartupKind.App, "Foo", @"C:\Apps\Foo\foo.exe"));
        inventory.Services.Add(Entry(StartupKind.Service, "FooSvc", @"c:\apps\foo\bin\svc.exe", enabled: false));
        inventory.Tasks.Add(Entry(StartupKind.Task, "FooTask", @"C:\Apps\Foo\updater.exe"));
        inventory.Apps.Add(Entry(StartupKind.App, "Other", @"C:\Apps\Else\else.exe"));
        var foo = Program("Foo", @"C:\Apps\Foo\");

        var found = await Scanner(inventory).FindAsync([foo], CancellationToken.None);

        Assert.Equal(3, found.Count);
        Assert.All(found, item => Assert.Same(foo, item.Entry));
        Assert.Contains(found, item => item.Kind == UninstallResidueKind.Autostart && item.Name == "Foo" && item.Enabled);
        Assert.Contains(found, item => item.Kind == UninstallResidueKind.Service && item.Name == "FooSvc" && !item.Enabled);
        Assert.Contains(found, item => item.Kind == UninstallResidueKind.Task && item.Name == "FooTask");
    }

    [Fact]
    public async Task A_folder_with_the_same_prefix_but_another_name_is_not_found()
    {
        var inventory = new Inventory();
        inventory.Apps.Add(Entry(StartupKind.App, "FooBar", @"C:\Apps\FooBar\foobar.exe"));
        inventory.Services.Add(Entry(StartupKind.Service, "FooBarSvc", @"C:\Apps\Foo2\svc.exe"));
        inventory.Tasks.Add(Entry(StartupKind.Task, "Itself", @"C:\Apps\Foo"));

        var found = await Scanner(inventory).FindAsync([Program("Foo", @"C:\Apps\Foo")], CancellationToken.None);

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"Foo")]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Program Files")]
    public async Task Nothing_is_found_without_an_install_location(string location)
    {
        var inventory = new Inventory();
        inventory.Apps.Add(Entry(StartupKind.App, "Foo", @"C:\Program Files\Foo\foo.exe"));
        inventory.Services.Add(Entry(StartupKind.Service, "Foo", @"C:\Windows\System32\foo.exe"));
        inventory.Tasks.Add(Entry(StartupKind.Task, "Foo", @"C:\Foo\foo.exe"));

        var found = await Scanner(inventory).FindAsync([Program("Foo", location)], CancellationToken.None);

        Assert.Empty(found);
    }

    [Fact]
    public async Task Enumerator_failure_returns_nothing()
    {
        var inventory = new Inventory { Fails = new InvalidOperationException("access denied") };
        inventory.Apps.Add(Entry(StartupKind.App, "Foo", @"C:\Apps\Foo\foo.exe"));

        var found = await Scanner(inventory).FindAsync([Program("Foo", @"C:\Apps\Foo")], CancellationToken.None);

        Assert.Empty(found);
    }

    [Fact]
    public async Task One_unreadable_list_does_not_hide_what_the_others_found()
    {
        var inventory = new Inventory { AppsFail = new InvalidOperationException("registry unreadable") };
        inventory.Services.Add(Entry(StartupKind.Service, "FooSvc", @"C:\Apps\Foo\svc.exe"));

        var found = await Scanner(inventory).FindAsync([Program("Foo", @"C:\Apps\Foo")], CancellationToken.None);

        Assert.Equal("FooSvc", Assert.Single(found).Name);
    }

    [Fact]
    public async Task A_cancelled_read_is_not_swallowed()
    {
        using var source = new CancellationTokenSource();
        var inventory = new Inventory { Fails = new OperationCanceledException(source.Token) };
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Scanner(inventory).FindAsync([Program("Foo", @"C:\Apps\Foo")], source.Token));
    }

    [Fact]
    public async Task A_file_in_two_nested_folders_belongs_to_the_deepest_program_and_is_listed_once()
    {
        var inventory = new Inventory();
        inventory.Apps.Add(Entry(StartupKind.App, "Plugin", @"C:\Apps\Suite\Plugin\plugin.exe"));
        var suite = Program("Suite", @"C:\Apps\Suite");
        var plugin = Program("Plugin", @"C:\Apps\Suite\Plugin");

        var found = await Scanner(inventory).FindAsync([suite, plugin], CancellationToken.None);

        Assert.Same(plugin, Assert.Single(found).Entry);
    }

    [Fact]
    public async Task Slashes_dots_and_quotes_in_the_recorded_folder_still_match()
    {
        var inventory = new Inventory();
        inventory.Apps.Add(Entry(StartupKind.App, "Foo", @"C:\Games\Foo\bin\..\foo.exe"));

        var found = await Scanner(inventory).FindAsync([Program("Foo", "\"C:/Games/Foo/\"")], CancellationToken.None);

        Assert.Single(found);
    }

    [Fact]
    public async Task An_entry_without_a_path_is_never_matched_by_its_name()
    {
        var inventory = new Inventory();
        inventory.Services.Add(Entry(StartupKind.Service, "Foo", null));
        inventory.Tasks.Add(Entry(StartupKind.Task, "Foo", string.Empty));

        var found = await Scanner(inventory).FindAsync([Program("Foo", @"C:\Apps\Foo")], CancellationToken.None);

        Assert.Empty(found);
    }

    [Fact]
    public async Task A_service_in_a_folder_a_still_installed_program_claims_is_not_residue()
    {
        var inventory = new Inventory();
        inventory.Services.Add(Entry(StartupKind.Service, "SuiteSvc", @"C:\Apps\Suite\svc.exe"));
        inventory.Tasks.Add(Entry(StartupKind.Task, "SuiteTask", @"C:\Apps\Suite\Tools	ask.exe"));
        var installed = new LeftoverClaims().WithText(null, null, [@"C:\Apps\Suite"]);

        var found = await Scanner(inventory).FindAsync([Program("SuiteTool", @"C:\Apps\Suite")], installed, CancellationToken.None);

        Assert.Empty(found);
    }

    [Fact]
    public async Task A_removed_program_in_a_deeper_folder_still_owns_its_own_items()
    {
        var inventory = new Inventory();
        inventory.Services.Add(Entry(StartupKind.Service, "ToolSvc", @"C:\Apps\Suite\Tool\svc.exe"));
        inventory.Services.Add(Entry(StartupKind.Service, "SuiteSvc", @"C:\Apps\Suite\svc.exe"));
        var installed = new LeftoverClaims().WithText(null, null, [@"C:\Apps\Suite"]);

        var found = await Scanner(inventory).FindAsync([Program("Tool", @"C:\Apps\Suite\Tool")], installed, CancellationToken.None);

        Assert.Equal("ToolSvc", Assert.Single(found).Name);
    }

    [Fact]
    public async Task Without_installed_claims_the_removed_folder_alone_decides()
    {
        var inventory = new Inventory();
        inventory.Services.Add(Entry(StartupKind.Service, "SuiteSvc", @"C:\Apps\Suite\svc.exe"));

        var found = await Scanner(inventory).FindAsync([Program("SuiteTool", @"C:\Apps\Suite")], new LeftoverClaims(), CancellationToken.None);

        Assert.Single(found);
    }

    [Theory]
    [InlineData(Environment.SpecialFolder.CommonProgramFiles)]
    [InlineData(Environment.SpecialFolder.CommonProgramFilesX86)]
    [InlineData(Environment.SpecialFolder.Desktop)]
    [InlineData(Environment.SpecialFolder.MyDocuments)]
    public async Task A_record_that_names_a_shared_user_or_common_folder_matches_nothing(Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        var inventory = new Inventory();
        inventory.Apps.Add(Entry(StartupKind.App, "Other", Path.Combine(path, "other", "other.exe")));

        var found = await Scanner(inventory).FindAsync([Program("Foo", path)], CancellationToken.None);

        Assert.Empty(found);
    }

    [Theory]
    [InlineData(Environment.SpecialFolder.LocalApplicationData, "Programs")]
    [InlineData(Environment.SpecialFolder.UserProfile, "Downloads")]
    public async Task A_record_that_names_the_per_user_programs_or_downloads_folder_matches_nothing(
        Environment.SpecialFolder parent, string leaf)
    {
        var path = Path.Combine(Environment.GetFolderPath(parent, Environment.SpecialFolderOption.DoNotVerify), leaf);
        var inventory = new Inventory();
        inventory.Apps.Add(Entry(StartupKind.App, "Other", Path.Combine(path, "other", "other.exe")));

        var found = await Scanner(inventory).FindAsync([Program("Foo", path)], CancellationToken.None);

        Assert.Empty(found);
    }
}
