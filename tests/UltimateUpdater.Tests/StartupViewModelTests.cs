using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Startup;
using UltimateUpdater.ViewModels.Startup;

namespace UltimateUpdater.Tests;

/// <summary>The Startup window's view model against a fake inventory and a fake admin helper: what the tabs list, what the menus offer, where a change goes.</summary>
public abstract class StartupViewModelFixture : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    protected readonly string _folder = TestTempRun.Create("wu-startup-vm-");
    protected readonly LoggingService _logging = new(_ => { });
    protected readonly FakeInventory _inventory = new();
    protected readonly FakeAdmin _admin = new();
    protected readonly List<string> _opened = [];
    protected readonly List<string> _recycled = [];
    protected readonly SettingsService _settings;
    protected readonly List<StartupViewModel> _models = [];

    protected StartupViewModelFixture()
    {
        _settings = new SettingsService(_logging, Path.Combine(_folder, "settings.json"));
    }

    public void Dispose()
    {
        foreach (var model in _models)
            model.Dispose();
    }

    protected sealed class FakeInventory : IStartupInventory
    {
        public List<StartupEntry> Apps { get; } = [];
        public List<StartupEntry> Services { get; } = [];
        public List<StartupEntry> Tasks { get; } = [];
        public int Unreadable { get; set; }

        public Task<IReadOnlyList<StartupEntry>> ReadAppsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<StartupEntry>>(Apps.ToList());
        public Task<IReadOnlyList<StartupEntry>> ReadServicesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<StartupEntry>>(Services.ToList());
        public Task<IReadOnlyList<StartupEntry>> ReadTasksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<StartupEntry>>(Tasks.ToList());

        public Task<(IReadOnlyList<StartupEntry> Entries, int Unreadable)> ReadTasksWithUnreadableAsync(CancellationToken cancellationToken) =>
            Task.FromResult<(IReadOnlyList<StartupEntry>, int)>((Tasks.ToList(), Unreadable));
    }

    protected sealed class FakeAdmin : IStartupAdminHost
    {
        public bool WasDeclined { get; set; }
        public bool Runs { get; set; } = true;
        public List<string> Sent { get; } = [];

        public Task<bool> RunAsync(string kind, object payload, Func<string, bool> onLine, bool exclusive,
            ElevationSummary? summary, CancellationToken cancellationToken)
        {
            Sent.Add(JsonSerializer.Serialize(payload, Json));
            if (!Runs)
                return Task.FromResult(false);

            var count = ((System.Collections.ICollection)payload).Count;
            for (var index = 0; index < count; index++)
            {
                onLine(JsonSerializer.Serialize(new InstallProgressMessage
                {
                    Type = "result", SourceId = StartupWorker.SourceId, ItemId = index.ToString(), Success = true,
                }, Json));
            }

            onLine("""{"type":"done"}""");
            return Task.FromResult(true);
        }
    }

    protected StartupViewModel Model()
    {
        var changer = new StartupChanger(_logging, new StartupChangerOptions
        {
            Admin = _admin,
            Backup = FakeBackup,
            BackupValues = FakeBackup,
            OpenUri = _opened.Add,
            UserRootPath = @"Software\UltimateUpdaterTests\" + Path.GetFileName(_folder),
        });
        var guard = new StartupGuard(
            _logging, new AutomationStateStore(_logging, Path.Combine(_folder, "state.json")),
            _ => _inventory.Apps, (_, _) => StartupChangeOutcome.Done);
        var folders = new StartupFolderEditor(_logging, new StartupFolderEditorOptions
        {
            UserFolder = _folder,
            CommonFolder = _folder,
            Admin = _admin,
            Backup = FakeBackup,
            UserSid = "S-1-5-21-1-2-3-1001",
            UserRootPath = @"Software\UltimateUpdaterTests\" + Path.GetFileName(_folder),
            Recycle = path =>
            {
                _recycled.Add(path);
                File.Delete(path);
                return true;
            },
        });
        var model = new StartupViewModel(_inventory, changer, folders, _settings, _logging, guard)
        {
            Confirm = (_, _, _) => true,
            DependentsReader = _ => ["Dependent1"],
        };
        _models.Add(model);
        return model;
    }

    private static Task<RegistryBackupService.RegistryBackupResult?> FakeBackup(IReadOnlyList<string> roots, CancellationToken token) =>
        Task.FromResult<RegistryBackupService.RegistryBackupResult?>(new RegistryBackupService.RegistryBackupResult("backup.reg", roots));

    protected static StartupEntry App(
        string name, bool system = false, bool locked = false, StartupScope scope = StartupScope.User,
        StartupLocation location = StartupLocation.RunUser) => new()
    {
        Kind = StartupKind.App, Location = location, Scope = scope, Name = name, DisplayName = name, Enabled = true,
        ExecutablePath = @"C:\Apps\" + name + ".exe", Command = @"C:\Apps\" + name + ".exe", IsSystem = system, Locked = locked,
    };

    protected static StartupEntry Service(string name, bool locked = false, StartupServiceStartType type = StartupServiceStartType.Automatic) => new()
    {
        Kind = StartupKind.Service, Location = StartupLocation.Service, Scope = StartupScope.Machine, Name = name, DisplayName = name,
        ServiceName = name, StartType = type, Enabled = type != StartupServiceStartType.Disabled, Locked = locked, IsSystem = locked,
        ExecutablePath = @"C:\Windows\System32\" + name + ".exe",
    };

    protected static StartupEntry NewTask(string name, string path, bool own = false) => new()
    {
        Kind = StartupKind.Task, Location = StartupLocation.Task, Scope = StartupScope.Machine, Name = name, DisplayName = name,
        TaskPath = path, Enabled = true, IsOwn = own,
    };

    protected static StartupRowViewModel Row(StartupViewModel model, StartupTab tab, string name) =>
        model.Sections.Single(section => section.Kind == tab).All.Single(row => row.Name == name);

    protected static string[] Keys(StartupRowViewModel row) => row.Menu.Select(item => item.Key).ToArray();

    protected static StartupMenuItem Item(StartupRowViewModel row, string key) => row.Menu.Single(item => item.Key == key);
}

/// <summary>What the Startup window lists and offers per row, and where a change goes, against fakes only.</summary>
public sealed class StartupViewModelTests : StartupViewModelFixture
{
    [Fact]
    public async Task System_rows_are_hidden_by_default_and_counted()
    {
        _inventory.Apps.AddRange([App("Discord"), App("SecurityHealth", system: true), App("Teams")]);
        var model = Model();

        await model.OpenAsync();

        Assert.True(model.HideSystemEntries);
        Assert.Equal(["Discord", "Teams"], model.ActiveSection.Rows.Select(row => row.Name).ToArray());
        Assert.Equal(1, model.HiddenCount);
        Assert.True(model.HasHidden);
        Assert.Contains("1", model.HiddenCountText);
    }

    [Fact]
    public async Task Turning_the_filter_off_shows_system_rows_greyed()
    {
        _inventory.Apps.AddRange([App("Discord"), App("SecurityHealth", system: true)]);
        var model = Model();
        await model.OpenAsync();

        model.HideSystemEntries = false;

        Assert.Equal(2, model.ActiveSection.Rows.Count);
        Assert.Equal(0, model.HiddenCount);
        Assert.True(model.ActiveSection.Rows.Single(row => row.Name == "SecurityHealth").IsGreyed);
        Assert.False(model.ActiveSection.Rows.Single(row => row.Name == "Discord").IsGreyed);
        Assert.False(_settings.Current.StartupManager.HideSystemEntries);
    }

    [Fact]
    public async Task A_locked_row_offers_no_change_command_that_is_enabled()
    {
        _inventory.Services.Add(Service("RpcSs", locked: true));
        var model = Model();
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Services);
        await model.PendingLoad;
        model.HideSystemEntries = false;

        var row = Row(model, StartupTab.Services, "RpcSs");

        Assert.True(row.IsLocked);
        Assert.Equal(LocalizationService.Instance["StartupRiskSystemCritical"], row.InfoText);
        string[] changing = ["service-start", "service-stop", "service-restart", "start-type"];
        Assert.All(changing, key => Assert.False(Item(row, key).IsEnabled, key));
        Assert.All(Item(row, "start-type").Children, child => Assert.False(child.IsEnabled));
        Assert.True(Item(row, "open-services").IsEnabled);
    }

    [Fact]
    public async Task A_locked_app_row_changes_nothing()
    {
        _inventory.Apps.Add(App("Guard", system: true, locked: true));
        var model = Model();
        await model.OpenAsync();
        model.HideSystemEntries = false;

        var row = Row(model, StartupTab.Apps, "Guard");

        Assert.False(Item(row, "disable").IsEnabled);
        Assert.False(Item(row, "start").IsEnabled);
        Assert.True(Item(row, "open-folder").IsEnabled);
    }

    [Fact]
    public async Task A_task_under_the_Microsoft_folder_has_no_delete_item()
    {
        _inventory.Tasks.AddRange([NewTask("Cleanup", @"\Microsoft\Windows\Cleanup"), NewTask("Backup", @"\Vendor\Backup"), NewTask("Own", @"\UltimateUpdater Scan", own: true)]);
        var model = Model();
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Tasks);
        await model.PendingLoad;

        Assert.DoesNotContain("task-delete", Keys(Row(model, StartupTab.Tasks, "Cleanup")));
        Assert.DoesNotContain("task-delete", Keys(Row(model, StartupTab.Tasks, "Own")));
        Assert.Contains("task-delete", Keys(Row(model, StartupTab.Tasks, "Backup")));
    }

    [Fact]
    public async Task The_unreadable_task_count_is_kept_for_the_tasks_tab()
    {
        _inventory.Unreadable = 3;
        var model = Model();
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Tasks);
        await model.PendingLoad;

        Assert.Equal(3, model.ActiveSection.UnreadableCount);
        Assert.True(model.ActiveSection.HasUnreadable);
    }

    [Fact]
    public async Task A_machine_task_change_goes_to_the_elevated_helper_as_one_batch()
    {
        _inventory.Tasks.Add(NewTask("Backup", @"\Microsoft\Vendor\Backup"));
        var model = Model();
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Tasks);
        await model.PendingLoad;

        await Item(Row(model, StartupTab.Tasks, "Backup"), "disable").InvokeAsync();

        var sent = Assert.Single(_admin.Sent);
        Assert.Contains("task-enabled", sent);
        Assert.False(model.HasStatus);
    }

    [Fact]
    public async Task A_turned_down_prompt_shows_the_cancelled_line()
    {
        _inventory.Tasks.Add(NewTask("Backup", @"\Microsoft\Vendor\Backup"));
        _admin.Runs = false;
        _admin.WasDeclined = true;
        var model = Model();
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Tasks);
        await model.PendingLoad;

        await Item(Row(model, StartupTab.Tasks, "Backup"), "disable").InvokeAsync();

        Assert.True(model.IsStatusError);
        Assert.Equal(LocalizationService.Instance["StartupNeedsAdminCancelled"], model.StatusMessage);
    }

    [Fact]
    public async Task Deleting_a_task_asks_first_and_sends_the_delete()
    {
        _inventory.Tasks.Add(NewTask("Backup", @"\Vendor\Backup"));
        var model = Model();
        var asked = new List<string>();
        model.Confirm = (headline, _, _) =>
        {
            asked.Add(headline);
            return false;
        };
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Tasks);
        await model.PendingLoad;
        var row = Row(model, StartupTab.Tasks, "Backup");

        await Item(row, "task-delete").InvokeAsync();
        Assert.Empty(_admin.Sent);
        Assert.Single(asked);

        model.Confirm = (_, _, _) => true;
        await Item(row, "task-delete").InvokeAsync();
        Assert.Contains("task-delete", Assert.Single(_admin.Sent));
    }

    [Fact]
    public async Task Keeping_off_is_offered_for_a_user_entry_only_and_pins_it()
    {
        _inventory.Apps.AddRange([App("Discord"), App("Vendor", scope: StartupScope.Machine, location: StartupLocation.RunMachine)]);
        var model = Model();
        await model.OpenAsync();

        Assert.DoesNotContain("keep-off", Keys(Row(model, StartupTab.Apps, "Vendor")));
        var row = Row(model, StartupTab.Apps, "Discord");
        Assert.Contains("keep-off", Keys(row));

        await Item(row, "keep-off").InvokeAsync();

        var pin = Assert.Single(_settings.Current.StartupManager.Pins);
        Assert.Equal("Discord", pin.Name);
        Assert.True(row.IsKeptOff);
        Assert.Contains("keep-off-release", Keys(row));

        await Item(row, "keep-off-release").InvokeAsync();
        Assert.Empty(_settings.Current.StartupManager.Pins);
        Assert.False(row.IsKeptOff);
    }

    [Fact]
    public async Task A_Store_app_row_opens_the_Windows_page_instead_of_switching()
    {
        _inventory.Apps.Add(App("Photos", location: StartupLocation.StoreApp));
        var model = Model();
        await model.OpenAsync();
        var row = Row(model, StartupTab.Apps, "Photos");

        Assert.DoesNotContain("enable", Keys(row));
        Assert.DoesNotContain("disable", Keys(row));
        await Item(row, "open-settings").InvokeAsync();

        Assert.Equal([StartupChanger.StartupAppsSettingsUri], _opened);
    }

    [Fact]
    public async Task A_broken_user_entry_offers_removal_and_a_working_one_does_not()
    {
        _inventory.Apps.AddRange([App("Gone") with { TargetMissing = true }, App("Here")]);
        var model = Model();
        await model.OpenAsync();

        Assert.Contains("remove-broken", Keys(Row(model, StartupTab.Apps, "Gone")));
        Assert.DoesNotContain("remove-broken", Keys(Row(model, StartupTab.Apps, "Here")));
    }

    [Fact]
    public async Task The_search_narrows_the_rows_and_the_last_tab_is_remembered()
    {
        _inventory.Apps.AddRange([App("Discord"), App("Teams")]);
        var model = Model();
        await model.OpenAsync();

        model.SearchText = "disc";
        Assert.Equal(["Discord"], model.ActiveSection.Rows.Select(row => row.Name).ToArray());
        Assert.True(model.TryClearSearchOnEscape());
        Assert.Equal(2, model.ActiveSection.Rows.Count);

        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Services);
        await model.PendingLoad;
        Assert.Equal("services", _settings.Current.StartupManager.LastTab);
    }
}

/// <summary>Service changes read the real HKLM service keys to prepare the undo copy, so they run as Integration.</summary>
[Trait("Layer", "Integration")]
public sealed class StartupViewModelServiceTests : StartupViewModelFixture
{
    [Fact]
    public async Task A_service_stop_asks_and_names_the_running_dependents()
    {
        _inventory.Services.Add(Service("Spooler"));
        var model = Model();
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Services);
        await model.PendingLoad;
        var row = Row(model, StartupTab.Services, "Spooler");

        model.Confirm = (_, _, _) => false;
        await Item(row, "service-stop").InvokeAsync();
        Assert.Empty(_admin.Sent);

        model.Confirm = (_, _, _) => true;
        await Item(row, "service-stop").InvokeAsync();
        var sent = Assert.Single(_admin.Sent);
        Assert.Contains("service-stop", sent);
        Assert.Contains("Dependent1", sent);
    }

    [Fact]
    public async Task The_start_type_submenu_ticks_the_current_type_and_a_change_is_confirmed()
    {
        _inventory.Services.Add(Service("Spooler", type: StartupServiceStartType.Manual));
        var model = Model();
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Services);
        await model.PendingLoad;
        var submenu = Item(Row(model, StartupTab.Services, "Spooler"), "start-type");

        Assert.Equal(4, submenu.Children.Count);
        Assert.Equal(["start-type-manual"], submenu.Children.Where(child => child.IsChecked).Select(child => child.Key).ToArray());

        var asked = 0;
        model.Confirm = (_, _, _) =>
        {
            asked++;
            return true;
        };
        await submenu.Children.Single(child => child.Key == "start-type-disabled").InvokeAsync();
        Assert.Equal(1, asked);
        Assert.Contains("service-start-type", Assert.Single(_admin.Sent));
    }
}
