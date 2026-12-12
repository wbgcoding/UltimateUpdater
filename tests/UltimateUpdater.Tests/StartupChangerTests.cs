using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>StartupChanger on an alternate HKCU subkey and a temp startup folder; nothing real is touched.</summary>
[Trait("Layer", "Integration")]
public sealed class StartupChangerTests : IDisposable
{
    private const string RunPath = StartupAppReader.CurrentVersion + @"\Run";
    private const string RunOncePath = StartupAppReader.CurrentVersion + @"\RunOnce";
    private const string ApprovedRun = StartupAppReader.ApprovedRoot + @"\Run";
    private const string ApprovedFolder = StartupAppReader.ApprovedRoot + @"\StartupFolder";

    private readonly string _rootPath = @"Software\wu-test-startup-" + Guid.NewGuid().ToString("N");
    private readonly string _folder = Directory.CreateTempSubdirectory("wu-startup-").FullName;
    private readonly List<string> _log = [];
    private readonly List<string> _recycled = [];
    private readonly List<(string Target, string? Arguments)> _launched = [];
    private readonly List<string> _folders = [];
    private readonly List<string> _uris = [];
    private readonly List<IReadOnlyList<string>> _backups = [];
    private readonly FakeTasks _tasks = new();
    private bool _backupSucceeds = true;
    private bool _recycleSucceeds = true;
    private readonly DateTime _now = new(2026, 12, 9, 10, 30, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_rootPath, throwOnMissingSubKey: false);
        Directory.Delete(_folder, recursive: true);
    }

    private StartupChanger Changer() => new(new LoggingService(_log.Add), Options());

    private StartupChangerOptions Options() => new()
    {
        UserRootPath = _rootPath,
        UserStartupFolder = _folder,
        UtcNow = () => _now,
        Backup = (roots, _) =>
        {
            _backups.Add(roots);
            return Task.FromResult<RegistryBackupService.RegistryBackupResult?>(
                _backupSucceeds ? new RegistryBackupService.RegistryBackupResult("backup.reg", roots) : null);
        },
        Recycle = path =>
        {
            _recycled.Add(path);
            return _recycleSucceeds;
        },
        Launch = (target, arguments) => _launched.Add((target, arguments)),
        OpenFolder = _folders.Add,
        OpenUri = _uris.Add,
        Tasks = _tasks,
    };

    private RegistryKey Key(string path, bool create = true)
    {
        var full = _rootPath + @"\" + path;
        return (create ? Registry.CurrentUser.CreateSubKey(full, writable: true) : Registry.CurrentUser.OpenSubKey(full, writable: false))!;
    }

    private byte[]? Approval(string key, string name)
    {
        using var k = Key(key, create: false);
        return k?.GetValue(name) as byte[];
    }

    private static StartupEntry App(StartupLocation location, string name, StartupScope scope = StartupScope.User,
        string? exe = null, bool missing = false, string? command = null) => new()
    {
        Kind = StartupKind.App,
        Location = location,
        Scope = scope,
        Name = name,
        DisplayName = name,
        ExecutablePath = exe,
        TargetMissing = missing,
        Command = command,
        Enabled = true,
    };

    [Fact]
    public void Disable_and_enable_write_the_task_manager_bytes()
    {
        var changer = Changer();
        var entry = App(StartupLocation.RunUser, "Tool");

        Assert.Equal(StartupChangeOutcome.Done, changer.SetEnabled(entry, enabled: false));
        var off = Approval(ApprovedRun, "Tool")!;
        Assert.Equal(12, off.Length);
        Assert.Equal(0x03, off[0]);
        Assert.Equal(_now.ToFileTimeUtc(), BinaryPrimitives.ReadInt64LittleEndian(off.AsSpan(4)));
        Assert.False(StartupApprovedCodec.IsEnabled(off));

        Assert.Equal(StartupChangeOutcome.Done, changer.SetEnabled(entry, enabled: true));
        var on = Approval(ApprovedRun, "Tool")!;
        Assert.Equal(12, on.Length);
        Assert.Equal(0x02, on[0]);
        Assert.True(StartupApprovedCodec.IsEnabled(on));
    }

    [Fact]
    public void Run_once_shares_the_run_switch_and_a_folder_entry_uses_its_own()
    {
        var changer = Changer();

        Assert.Equal(StartupChangeOutcome.Done, changer.SetEnabled(App(StartupLocation.RunOnceUser, "Once"), false));
        Assert.Equal(StartupChangeOutcome.Done, changer.SetEnabled(App(StartupLocation.StartupFolderUser, "Chat.lnk"), false));

        Assert.NotNull(Approval(ApprovedRun, "Once"));
        Assert.NotNull(Approval(ApprovedFolder, "Chat.lnk"));
    }

    [Theory]
    [InlineData(StartupLocation.RunMachine)]
    [InlineData(StartupLocation.RunMachine32)]
    [InlineData(StartupLocation.RunOnceMachine)]
    [InlineData(StartupLocation.StartupFolderCommon)]
    public async Task A_machine_entry_needs_the_admin_helper_and_nothing_is_written(StartupLocation location)
    {
        var entry = App(location, "Tool", StartupScope.Machine);

        Assert.Equal(StartupChangeOutcome.NeedsElevation, Changer().SetEnabled(entry, false));
        Assert.Equal(StartupChangeOutcome.NeedsElevation,
            await Changer().RemoveBrokenAsync(entry with { TargetMissing = true, ExecutablePath = @"C:\wu-gone\a.exe" }));

        Assert.Null(Approval(ApprovedRun, "Tool"));
        Assert.Null(Approval(ApprovedFolder, "Tool"));
    }

    [Fact]
    public void A_service_needs_the_admin_helper()
    {
        var service = new StartupEntry
        {
            Kind = StartupKind.Service, Location = StartupLocation.Service, Scope = StartupScope.Machine,
            Name = "Spooler", DisplayName = "Spooler", ServiceName = "Spooler",
        };

        Assert.Equal(StartupChangeOutcome.NeedsElevation, Changer().SetEnabled(service, false));
    }

    [Fact]
    public void A_store_app_opens_the_windows_page_and_a_locked_one_is_refused()
    {
        var store = App(StartupLocation.StoreApp, @"Example_8wekyb3d8bbwe\Task");

        Assert.Equal(StartupChangeOutcome.OpenedSettings, Changer().SetEnabled(store, false));
        Assert.Equal(["ms-settings:startupapps"], _uris);
        Assert.Equal(StartupChangeOutcome.Refused, Changer().SetEnabled(store with { Locked = true }, false));
        Assert.True(UltimateUpdater.Services.Platform.UriLauncher.IsAllowedUri("ms-settings:startupapps"));
    }

    private static StartupEntry TaskEntry(string path, bool own = false) => new()
    {
        Kind = StartupKind.Task, Location = StartupLocation.Task, Scope = StartupScope.User,
        Name = path, DisplayName = path, TaskPath = path, IsOwn = own,
    };

    [Fact]
    public void A_task_of_the_account_is_switched_and_started_through_the_scheduler()
    {
        var changer = Changer();
        var entry = TaskEntry(@"\MyBackup");

        Assert.Equal(StartupChangeOutcome.Done, changer.SetEnabled(entry, false));
        Assert.Equal(StartupChangeOutcome.Done, changer.Start(entry));

        Assert.Equal([@"\MyBackup=False"], _tasks.Enabled);
        Assert.Equal([@"\MyBackup"], _tasks.Ran);
    }

    [Fact]
    public void An_own_task_and_a_bad_task_path_are_refused_and_a_microsoft_task_is_left_to_the_helper()
    {
        var changer = Changer();

        Assert.Equal(StartupChangeOutcome.Refused, changer.SetEnabled(TaskEntry(@"\UltimateUpdater Scan S-1-5-21-1-2-3-1001"), false));
        Assert.Equal(StartupChangeOutcome.Refused, changer.SetEnabled(TaskEntry(@"\UltimateUpdater Scan S-1-5-21-1-2-3-1001", own: true), false));
        Assert.Equal(StartupChangeOutcome.Refused, changer.SetEnabled(TaskEntry(@"\..\Evil"), false));
        Assert.Equal(StartupChangeOutcome.NeedsElevation, changer.SetEnabled(TaskEntry(@"\Microsoft\Windows\X\Y"), false));
        Assert.Empty(_tasks.Enabled);
    }

    [Fact]
    public void A_foreign_task_that_borrows_the_app_name_is_switched_like_any_other()
    {
        var changer = Changer();

        Assert.Equal(StartupChangeOutcome.Done, changer.SetEnabled(TaskEntry(@"\Folder\UltimateUpdater Logon"), false));
        Assert.Equal([@"\Folder\UltimateUpdater Logon=False"], _tasks.Enabled);
    }

    [Fact]
    public void A_scheduler_access_denied_routes_to_the_admin_helper()
    {
        _tasks.Throw = new COMException("denied", StartupTaskControl.AccessDenied);

        Assert.Equal(StartupChangeOutcome.NeedsElevation, Changer().SetEnabled(TaskEntry(@"\Vendor\Updater"), false));
        Assert.Equal(StartupChangeOutcome.NeedsElevation, Changer().Start(TaskEntry(@"\Vendor\Updater")));

        _tasks.Throw = new COMException("other", unchecked((int)0x80041309));
        Assert.Equal(StartupChangeOutcome.Failed, Changer().SetEnabled(TaskEntry(@"\Vendor\Updater"), false));
    }

    [Fact]
    public async Task A_broken_run_value_is_backed_up_and_then_deleted()
    {
        using (var run = Key(RunPath))
        {
            run.SetValue("Gone", @"""C:\wu-gone\app.exe"" --x");
            run.SetValue("Other", @"C:\Windows\notepad.exe");
        }

        var entry = App(StartupLocation.RunUser, "Gone", exe: @"C:\wu-gone\app.exe", missing: true);
        var outcome = await Changer().RemoveBrokenAsync(entry);

        Assert.Equal(StartupChangeOutcome.Done, outcome);
        Assert.Equal([@"HKCU\" + _rootPath + @"\" + RunPath], _backups.Single());
        using var after = Key(RunPath, create: false);
        Assert.Null(after.GetValue("Gone"));
        Assert.NotNull(after.GetValue("Other"));
    }

    [Fact]
    public async Task Without_an_undo_copy_nothing_is_deleted()
    {
        using (var run = Key(RunPath))
            run.SetValue("Gone", @"C:\wu-gone\app.exe");
        _backupSucceeds = false;

        var outcome = await Changer().RemoveBrokenAsync(
            App(StartupLocation.RunUser, "Gone", exe: @"C:\wu-gone\app.exe", missing: true));

        Assert.Equal(StartupChangeOutcome.Failed, outcome);
        using var after = Key(RunPath, create: false);
        Assert.NotNull(after.GetValue("Gone"));
    }

    [Fact]
    public async Task A_target_that_exists_again_refuses_the_removal()
    {
        var program = Path.Combine(_folder, "back.exe");
        File.WriteAllText(program, "x");
        using (var run = Key(RunPath))
            run.SetValue("Back", program);

        // The entry is stale: it still says the target is missing.
        var outcome = await Changer().RemoveBrokenAsync(App(StartupLocation.RunUser, "Back", exe: program, missing: true));

        Assert.Equal(StartupChangeOutcome.Refused, outcome);
        Assert.Empty(_backups);
        using var after = Key(RunPath, create: false);
        Assert.NotNull(after.GetValue("Back"));
    }

    [Fact]
    public async Task Only_a_missing_target_of_an_app_entry_can_be_removed()
    {
        var healthy = App(StartupLocation.RunUser, "Fine", exe: @"C:\Windows\notepad.exe", missing: false);
        var noPath = App(StartupLocation.RunUser, "Fine", missing: true);

        Assert.Equal(StartupChangeOutcome.Refused, await Changer().RemoveBrokenAsync(healthy));
        Assert.Equal(StartupChangeOutcome.Refused, await Changer().RemoveBrokenAsync(noPath));
        Assert.Equal(StartupChangeOutcome.Refused, await Changer().RemoveBrokenAsync(
            App(StartupLocation.StoreApp, "x", exe: @"C:\wu-gone\a.exe", missing: true)));
    }

    [Fact]
    public async Task A_broken_startup_folder_file_goes_to_the_recycle_bin_and_is_never_hard_deleted()
    {
        var file = Path.Combine(_folder, "Gone.lnk");
        File.WriteAllText(file, "link");

        var outcome = await Changer().RemoveBrokenAsync(
            App(StartupLocation.StartupFolderUser, "Gone.lnk", exe: @"C:\wu-gone\a.exe", missing: true));

        Assert.Equal(StartupChangeOutcome.Done, outcome);
        Assert.Equal([file], _recycled);
        Assert.True(File.Exists(file), "the recycle seam is the only thing that removes it");
    }

    [Fact]
    public async Task A_folder_entry_name_that_is_a_path_is_refused()
    {
        var outcome = await Changer().RemoveBrokenAsync(
            App(StartupLocation.StartupFolderUser, @"..\..\Evil.lnk", exe: @"C:\wu-gone\a.exe", missing: true));

        Assert.Equal(StartupChangeOutcome.Refused, outcome);
        Assert.Empty(_recycled);
    }

    [Fact]
    public async Task The_real_backup_service_leaves_an_undo_file_with_the_value()
    {
        var backupFolder = Path.Combine(_folder, "undo");
        using (var run = Key(RunPath))
            run.SetValue("Gone", @"C:\wu-gone\app.exe");

        var changer = new StartupChanger(new LoggingService(_log.Add),
            Options() with { Backup = null },
            new RegistryCleanupSettings { BackupFolder = backupFolder, RetentionCount = 3 });
        var outcome = await changer.RemoveBrokenAsync(
            App(StartupLocation.RunUser, "Gone", exe: @"C:\wu-gone\app.exe", missing: true));

        Assert.Equal(StartupChangeOutcome.Done, outcome);
        var file = Directory.GetFiles(backupFolder).Single();
        Assert.Contains("wu-gone", File.ReadAllText(file));
    }

    [Fact]
    public void Start_runs_the_program_with_the_arguments_of_its_command()
    {
        var entry = App(StartupLocation.RunUser, "Chat", exe: @"C:\Apps\Chat\chat.exe",
            command: @"""C:\Apps\Chat\chat.exe"" --minimized --profile ""a b""");

        Assert.Equal(StartupChangeOutcome.Done, Changer().Start(entry));

        Assert.Equal((@"C:\Apps\Chat\chat.exe", @"--minimized --profile ""a b"""), _launched.Single());
    }

    [Fact]
    public void Start_launches_a_startup_folder_file_itself_and_refuses_what_it_cannot_resolve()
    {
        Assert.Equal(StartupChangeOutcome.Done, Changer().Start(App(StartupLocation.StartupFolderUser, "Chat.lnk")));
        Assert.Equal(Path.Combine(_folder, "Chat.lnk"), _launched.Single().Target);

        Assert.Equal(StartupChangeOutcome.Refused, Changer().Start(App(StartupLocation.StartupFolderUser, @"..\x.lnk")));
        Assert.Equal(StartupChangeOutcome.Refused, Changer().Start(App(StartupLocation.StoreApp, @"F_x\T")));
        Assert.Equal(StartupChangeOutcome.Refused, Changer().Start(
            App(StartupLocation.RunUser, "Gone", exe: @"C:\wu-gone\a.exe", missing: true, command: @"C:\wu-gone\a.exe")));
        Assert.Equal(StartupChangeOutcome.Refused, Changer().Start(
            App(StartupLocation.RunUser, "Odd", exe: @"C:\Apps\a.exe", command: @"cmd /c C:\Apps\a.exe")));
        Assert.Single(_launched);
    }

    [Theory]
    [InlineData(@"""C:\A b\x.exe"" -q", @"C:\A b\x.exe", "-q")]
    [InlineData(@"C:\A b\x.exe -q -z", @"C:\A b\x.exe", "-q -z")]
    [InlineData(@"C:\a\x.exe", @"C:\a\x.exe", null)]
    [InlineData(@"""C:\a\x.exe""", @"C:\a\x.exe", null)]
    public void The_argument_text_follows_the_program(string command, string exe, string? expected)
    {
        Assert.True(StartupChanger.TryArguments(command, exe, out var arguments));
        Assert.Equal(expected, arguments);
    }

    [Theory]
    [InlineData(@"C:\a\x.exe2 -q", @"C:\a\x.exe")]
    [InlineData(@"""C:\a\y.exe"" -q", @"C:\a\x.exe")]
    [InlineData(@"""C:\a\x.exe -q", @"C:\a\x.exe")]
    public void A_command_that_does_not_start_with_the_program_is_refused(string command, string exe) =>
        Assert.False(StartupChanger.TryArguments(command, exe, out _));

    [Fact]
    public void Location_and_search_open_the_right_things()
    {
        var changer = Changer();
        var chat = App(StartupLocation.RunUser, "Chat", exe: @"C:\Apps\Chat\chat.exe") with
        {
            DisplayName = "Chat & Co", Publisher = "Vendor Inc",
        };

        Assert.True(changer.OpenLocation(chat));
        Assert.True(changer.OpenLocation(App(StartupLocation.StartupFolderUser, "Chat.lnk")));
        Assert.False(changer.OpenLocation(App(StartupLocation.StoreApp, @"F_x\T")));
        Assert.Equal([@"C:\Apps\Chat", _folder], _folders);

        Assert.True(changer.SearchWeb(chat));
        Assert.Equal(["https://www.google.com/search?q=Chat%20%26%20Co%20Vendor%20Inc"], _uris);
    }

    private sealed class FakeTasks : IStartupTaskControl
    {
        public List<string> Enabled { get; } = [];
        public List<string> Ran { get; } = [];
        public Exception? Throw { get; set; }

        public bool Exists(string taskPath) => true;

        public void SetEnabled(string taskPath, bool enabled)
        {
            if (Throw is not null)
                throw Throw;
            Enabled.Add($"{taskPath}={enabled}");
        }

        public void Run(string taskPath)
        {
            if (Throw is not null)
                throw Throw;
            Ran.Add(taskPath);
        }

        public void Delete(string taskPath) => throw new NotSupportedException();
    }
}
