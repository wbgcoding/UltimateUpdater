using System.Runtime.InteropServices;
using Microsoft.Win32;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

public class StartupAppReaderTests : IDisposable
{
    private const RegistryHive User = RegistryHive.CurrentUser;
    private const RegistryHive Machine = RegistryHive.LocalMachine;
    private const RegistryView Native = RegistryView.Registry64;
    private const RegistryView Redirected = RegistryView.Registry32;
    private const string Run = StartupAppReader.CurrentVersion + @"\Run";
    private const string RunOnce = StartupAppReader.CurrentVersion + @"\RunOnce";
    private const string Approved = StartupAppReader.ApprovedRoot + @"\";
    private const string Store = StartupAppReader.StoreRoot;
    private const string Family = "Example.Tool_8wekyb3d8bbwe";
    private const string FullPackage = "Example.Tool_1.0.0.0_x64__8wekyb3d8bbwe";

    private readonly string _root = Directory.CreateTempSubdirectory("wu-startup-").FullName;
    private readonly RegistryTable _registry = new();
    private readonly List<string> _log = [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Run_and_RunOnce_read_approval_from_the_same_hive()
    {
        var path = FileIn(_root, "App.exe");
        var command = $"\"{path}\" --quiet";
        _registry.Set(User, Native, Run, "Enabled", command);
        _registry.Set(User, Native, Run, "Disabled", command);
        _registry.Set(User, Native, Run, "MissingApproval", command);
        _registry.Set(User, Native, RunOnce, "Once", command);
        _registry.Set(Machine, Native, RunOnce, "Once", command);
        _registry.Set(User, Native, Approved + "Run", "Enabled", Approval(true));
        _registry.Set(User, Native, Approved + "Run", "Disabled", Approval(false));
        _registry.Set(User, Native, Approved + "Run", "Once", Approval(false));

        var entries = Reader().Read();

        Assert.Equal(5, entries.Count);
        Assert.True(Find(entries, StartupLocation.RunUser, "Enabled").Enabled);
        Assert.False(Find(entries, StartupLocation.RunUser, "Disabled").Enabled);
        Assert.True(Find(entries, StartupLocation.RunUser, "MissingApproval").Enabled);
        Assert.False(Find(entries, StartupLocation.RunOnceUser, "Once").Enabled);
        Assert.True(Find(entries, StartupLocation.RunOnceMachine, "Once").Enabled);
        Assert.All(entries, entry => Assert.Equal(path, entry.ExecutablePath));
    }

    [Fact]
    public void Run32_reads_redirected_commands_and_its_own_native_approval_bucket()
    {
        var x64 = FileIn(_root, "native.exe");
        var x86 = FileIn(_root, "redirected.exe");
        _registry.Set(Machine, Native, Run, "Shared", x64);
        _registry.Set(Machine, Redirected, Run, "Shared", x86);
        _registry.Set(Machine, Native, Approved + "Run", "Shared", Approval(false));
        _registry.Set(Machine, Native, Approved + "Run32", "Shared", Approval(true));
        _registry.Set(Machine, Redirected, Approved + "Run32", "Shared", Approval(false));

        var entries = Reader().Read();
        var native = Find(entries, StartupLocation.RunMachine, "Shared");
        var redirected = Find(entries, StartupLocation.RunMachine32, "Shared");

        Assert.False(native.Enabled);
        Assert.Equal(x64, native.ExecutablePath);
        Assert.True(redirected.Enabled);
        Assert.Equal(x86, redirected.ExecutablePath);
        Assert.NotEqual(native.Id, redirected.Id);
    }

    [Fact]
    public void Local_missing_files_are_marked_and_unc_targets_are_kept_without_publisher_reads()
    {
        var path = Path.Combine(_root, "Unquoted missing app.exe");
        const string unc = @"\\example.invalid\share\Network App.exe";
        _registry.Set(User, Native, Run, "Missing", $"{path} --quiet");
        _registry.Set(User, Native, Run, "Remote", $"\"{unc}\" --quiet");
        var publisherReads = 0;

        var entries = Reader(companyName: _ =>
        {
            publisherReads++;
            return "Example";
        }).Read();

        var missing = Find(entries, StartupLocation.RunUser, "Missing");
        Assert.Equal(path, missing.ExecutablePath);
        Assert.True(missing.TargetMissing);
        var remote = Find(entries, StartupLocation.RunUser, "Remote");
        Assert.Equal(unc, remote.ExecutablePath);
        Assert.False(remote.TargetMissing);
        Assert.Equal(0, publisherReads);
    }

    [Fact]
    public void A_shell_link_in_the_startup_folder_uses_its_target_and_its_own_file_name_for_approval()
    {
        var userFolder = Directory.CreateDirectory(Path.Combine(_root, "user")).FullName;
        var commonFolder = Directory.CreateDirectory(Path.Combine(_root, "common")).FullName;
        var target = FileIn(_root, "Example tray.exe");
        var shortcut = Path.Combine(userFolder, "Example Tray.lnk");
        WriteShortcut(shortcut, target);
        FileIn(userFolder, "desktop.ini");
        FileIn(commonFolder, "shared.cmd");
        FileIn(commonFolder, "website.url");
        _registry.Set(User, Native, Approved + "StartupFolder", "Example Tray.lnk", Approval(false));
        _registry.Set(Machine, Native, Approved + "StartupFolder", "shared.cmd", Approval(false));

        var entries = Reader(userFolder, commonFolder).Read();

        Assert.Equal(3, entries.Count);
        var link = Find(entries, StartupLocation.StartupFolderUser, "Example Tray.lnk");
        Assert.Equal("Example Tray", link.DisplayName);
        Assert.Equal(target, link.ExecutablePath, ignoreCase: true);
        Assert.False(link.Enabled);
        Assert.False(link.TargetMissing);
        Assert.False(Find(entries, StartupLocation.StartupFolderCommon, "shared.cmd").Enabled);
        Assert.Null(Find(entries, StartupLocation.StartupFolderCommon, "website.url").ExecutablePath);
    }

    [Fact]
    public void Publisher_is_cached_per_executable_across_entries_and_reads()
    {
        var path = FileIn(_root, "Example.exe");
        _registry.Set(User, Native, Run, "One", path);
        _registry.Set(Machine, Native, Run, "Two", path);
        var calls = 0;
        var reader = Reader(companyName: _ =>
        {
            calls++;
            return "Example Company";
        });

        Assert.All(reader.Read(), entry => Assert.Equal("Example Company", entry.Publisher));
        Assert.All(reader.Read(), entry => Assert.Equal("Example Company", entry.Publisher));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Invalid_commands_are_logged_and_do_not_hide_other_entries()
    {
        _registry.Set(User, Native, Run, "Oversized", new string('x', 4097));
        _registry.Set(User, Native, Run, "WrongType", 4);
        _registry.Set(User, Native, Run, "Invalid", "\"unclosed");
        _registry.Set(User, Native, Run, "Valid", FileIn(_root, "Valid.exe"));
        _registry.Set(User, Native, Approved + "Run", "Valid", new byte[] { 0x03 });

        var valid = Assert.Single(Reader().Read());

        Assert.Equal("Valid", valid.Name);
        Assert.True(valid.Enabled);
        Assert.Contains(_log, line => line.Contains("skipped an invalid", StringComparison.Ordinal));
        Assert.Contains(_log, line => line.Contains("invalid approval", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(2, true, false)]
    [InlineData(4, false, true)]
    [InlineData(5, true, true)]
    public void Store_tasks_use_the_package_display_name_and_provisional_state_mapping(int state, bool enabled, bool locked)
    {
        _registry.AddSubkey(User, Native, Store, Family);
        _registry.AddSubkey(User, Native, $@"{Store}\{Family}", "Launch");
        _registry.AddSubkey(User, Native, $@"{Store}\{Family}", "Unrelated");
        _registry.Set(User, Native, $@"{Store}\{Family}\Launch", "State", state);
        _registry.PackageRoot = Path.Combine(_root, "package");

        var entry = Assert.Single(Reader().Read());

        Assert.Equal(StartupLocation.StoreApp, entry.Location);
        Assert.Equal($@"{Family}\Launch", entry.Name);
        Assert.Equal("Example Tool", entry.DisplayName);
        Assert.Equal(enabled, entry.Enabled);
        Assert.Equal(locked, entry.Locked);
    }

    private StartupAppReader Reader(string userFolder = "", string commonFolder = "",
        Func<string, string?>? companyName = null) =>
        new(new LoggingService(_log.Add), _registry, new PackagedApps(_registry), userFolder, commonFolder, companyName);

    private static StartupEntry Find(IEnumerable<StartupEntry> entries, StartupLocation location, string name) =>
        Assert.Single(entries, entry => entry.Location == location && entry.Name == name);

    private static byte[] Approval(bool enabled) => StartupApprovedCodec.Encode(enabled, DateTime.UnixEpoch);

    private static string FileIn(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "fixture");
        return path;
    }

    private static void WriteShortcut(string path, string target)
    {
        var written = new TaskCompletionSource<bool>();
        var thread = new Thread(() =>
        {
            try
            {
                var shellLink = new StartMenuShortcuts.ShellLink();
                try
                {
                    ((StartMenuShortcuts.IShellLinkW)shellLink).SetPath(target);
                    ((StartMenuShortcuts.IPersistFile)shellLink).Save(path, true);
                }
                finally
                {
                    Marshal.ReleaseComObject(shellLink);
                }

                written.SetResult(true);
            }
            catch (Exception ex)
            {
                written.SetException(ex);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        written.Task.GetAwaiter().GetResult();
    }

    [Fact]
    public void A_store_app_named_by_a_resource_reference_shows_the_resolved_name()
    {
        var package = new UltimateUpdater.Services.Platform.PackagedApps.Package(
            "ms-resource:AppStoreName", @"C:\Program Files\WindowsApps\Contoso.Chat_1.2.0.0_x64__abc123\", "Contoso.Chat_abc123");
        var asked = new List<string>();

        var name = StartupAppReader.ReadableName(package, "Contoso.Chat_abc123", source =>
        {
            asked.Add(source);
            return source.Contains("ms-resource://Contoso.Chat/resources/AppStoreName", StringComparison.Ordinal) ? "Contoso Chat" : null;
        });

        Assert.Equal("Contoso Chat", name);
        Assert.All(asked, source => Assert.StartsWith("@{Contoso.Chat_1.2.0.0_x64__abc123?", source, StringComparison.Ordinal));
    }

    [Fact]
    public void A_store_app_whose_resource_does_not_resolve_has_no_readable_name()
    {
        var package = new UltimateUpdater.Services.Platform.PackagedApps.Package(
            "ms-resource:AppStoreName", @"C:\Program Files\WindowsApps\Contoso.Chat_1.2.0.0_x64__abc123", "Contoso.Chat_abc123");

        Assert.Null(StartupAppReader.ReadableName(package, "Contoso.Chat_abc123", _ => null));
        Assert.Equal("Contoso", StartupAppReader.ReadableName(package with { Name = "Contoso" }, "Contoso.Chat_abc123", _ => null));
    }

    private sealed class RegistryTable : IStartupAppRegistry, IRegistryView
    {
        private readonly Dictionary<(RegistryHive, RegistryView, string, string), object> _values = new();
        private readonly Dictionary<(RegistryHive, RegistryView, string), List<string>> _subkeys = new();

        public string? PackageRoot { get; set; }

        public void Set(RegistryHive hive, RegistryView view, string path, string name, object value) =>
            _values[(hive, view, path, name)] = value;

        public void AddSubkey(RegistryHive hive, RegistryView view, string path, string name)
        {
            if (!_subkeys.TryGetValue((hive, view, path), out var names))
                _subkeys[(hive, view, path)] = names = [];

            names.Add(name);
        }

        public IReadOnlyList<string> ReadNames(RegistryHive hive, RegistryView view, string path, bool subkeys)
        {
            if (subkeys)
                return _subkeys.TryGetValue((hive, view, path), out var names) ? names : [];

            return _values.Keys.Where(key => (key.Item1, key.Item2, key.Item3) == (hive, view, path))
                .Select(key => key.Item4).ToList();
        }

        public object? ReadValue(RegistryHive hive, RegistryView view, string path, string name, int maxBytes) =>
            _values.GetValueOrDefault((hive, view, path, name));

        public IReadOnlyList<string> SubKeyNames(string keyPath) =>
            PackageRoot is not null && keyPath == PackagedApps.PackagesKey ? [FullPackage] : [];

        public string? Value(string keyPath, string valueName) =>
            keyPath == $@"{PackagedApps.PackagesKey}\{FullPackage}"
                ? valueName switch
                {
                    "DisplayName" => "Example Tool",
                    "PackageRootFolder" => PackageRoot,
                    _ => null,
                }
                : null;
    }
}

[Trait("Layer", "Integration")]
public class StartupAppReaderIntegrationTests
{
    [Fact]
    public void The_current_users_startup_registry_can_be_read_without_writes()
    {
        var reader = new StartupAppReader(new LoggingService(_ => { }));

        var entries = reader.ReadRegistry(RegistryHive.CurrentUser);

        Assert.All(entries, entry =>
        {
            Assert.Equal(StartupScope.User, entry.Scope);
            Assert.Equal(StartupKind.App, entry.Kind);
            Assert.True(entry.Location is StartupLocation.RunUser or StartupLocation.RunOnceUser or StartupLocation.StoreApp);
        });
    }
}
