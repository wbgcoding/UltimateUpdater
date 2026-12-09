using System.Text.Json;
using Microsoft.Win32;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>
/// StartupFolderEditor on a temp startup folder and an alternate HKCU subkey; the common folder route runs against a fake
/// admin helper. Nothing real is touched.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class StartupFolderEditorTests : IDisposable
{
    private const string ApprovedFolder = StartupAppReader.ApprovedRoot + @"\StartupFolder";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _rootPath = @"Software\wu-test-startup-folder-" + Guid.NewGuid().ToString("N");
    private readonly string _folder = Directory.CreateTempSubdirectory("wu-startup-").FullName;
    private readonly string _common = Directory.CreateTempSubdirectory("wu-startup-common-").FullName;
    private readonly string _targets = Directory.CreateTempSubdirectory("wu-startup-targets-").FullName;
    private readonly List<string> _recycled = [];
    private readonly List<IReadOnlyList<string>> _backups = [];
    private bool _backupSucceeds = true;

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_rootPath, throwOnMissingSubKey: false);
        Directory.Delete(_folder, recursive: true);
        Directory.Delete(_targets, recursive: true);
        Directory.Delete(_common, recursive: true);
    }

    private sealed class FakeAdmin : IStartupAdminHost
    {
        public bool WasDeclined { get; set; }
        public bool Runs { get; set; } = true;
        public string? Answer { get; set; }
        public List<(string Kind, string Payload, bool Exclusive)> Sent { get; } = [];

        public Task<bool> RunAsync(string kind, object payload, Func<string, bool> onLine, bool exclusive,
            ElevationSummary? summary, CancellationToken cancellationToken)
        {
            Sent.Add((kind, JsonSerializer.Serialize(payload, Json), exclusive));
            if (!Runs)
                return Task.FromResult(false);

            if (Answer is not null)
                onLine(Answer);

            onLine("""{"type":"done"}""");
            return Task.FromResult(true);
        }
    }

    private StartupFolderEditor Editor(FakeAdmin? admin = null, bool recycleWorks = true) => new(new LoggingService(), new StartupFolderEditorOptions
    {
        UserFolder = _folder,
        CommonFolder = _common,
        UserRootPath = _rootPath,
        UserSid = "S-1-5-21-1-2-3-1001",
        Admin = admin,
        Recycle = path =>
        {
            _recycled.Add(path);
            return recycleWorks;
        },
        Backup = (roots, _) =>
        {
            _backups.Add(roots);
            return Task.FromResult<RegistryBackupService.RegistryBackupResult?>(
                _backupSucceeds ? new RegistryBackupService.RegistryBackupResult("backup.reg", roots) : null);
        },
    });

    private string Target(string name = "tool.exe")
    {
        var path = Path.Combine(_targets, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private static StartupEntry Entry(string name, StartupLocation location = StartupLocation.StartupFolderUser) => new()
    {
        Kind = StartupKind.App,
        Location = location,
        Scope = location == StartupLocation.StartupFolderUser ? StartupScope.User : StartupScope.Machine,
        Name = name,
        DisplayName = name,
        Enabled = true,
    };

    private static string Result(bool success, string? detail = null) =>
        JsonSerializer.Serialize(new InstallProgressMessage
        {
            Type = "result", SourceId = StartupWorker.SourceId, ItemId = "0", Success = success, Detail = detail,
        }, Json);

    [Fact]
    public void Add_creates_a_shortcut_whose_target_and_arguments_match()
    {
        var target = Target();

        var result = Editor().AddShortcut(target, "--quiet", "My Tool");

        Assert.Equal(StartupFolderOutcome.Done, result.Outcome);
        Assert.Equal("My Tool.lnk", result.Name);
        var link = Path.Combine(_folder, "My Tool.lnk");
        Assert.Equal(target, StartMenuShortcuts.Read(link)?.Target, ignoreCase: true);
        Assert.Equal("--quiet", StartMenuShortcuts.ReadCommand(link)?.Arguments);
    }

    [Fact]
    public void Add_numbers_a_name_that_is_taken()
    {
        var target = Target();
        var editor = Editor();

        editor.AddShortcut(target, null, "Tool");
        var second = editor.AddShortcut(target, null, "Tool");
        var third = editor.AddShortcut(target, null, "Tool");

        Assert.Equal("Tool (2).lnk", second.Name);
        Assert.Equal("Tool (3).lnk", third.Name);
    }

    [Theory]
    [InlineData(@"a\b")]
    [InlineData("a/b")]
    [InlineData(@"..\x")]
    [InlineData("a:b")]
    [InlineData("a*b")]
    [InlineData("")]
    [InlineData("   ")]
    public void Add_refuses_a_name_that_is_not_a_plain_file_name(string name)
    {
        var result = Editor().AddShortcut(Target(), null, name);

        Assert.Equal(StartupFolderOutcome.Refused, result.Outcome);
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public void Add_refuses_a_name_over_120_characters_a_network_target_a_missing_target_and_long_arguments()
    {
        var editor = Editor();

        Assert.Equal(StartupFolderOutcome.Refused, editor.AddShortcut(Target(), null, new string('n', 121)).Outcome);
        Assert.Equal(StartupFolderOutcome.Refused, editor.AddShortcut(@"\\server\share\tool.exe", null, "Net").Outcome);
        Assert.Equal(StartupFolderOutcome.Refused, editor.AddShortcut(Path.Combine(_targets, "missing.exe"), null, "Gone").Outcome);
        Assert.Equal(StartupFolderOutcome.Refused, editor.AddShortcut(Target(), new string('a', 1025), "Long").Outcome);
        Assert.Equal(StartupFolderOutcome.Done, editor.AddShortcut(Target(), new string('a', 1024), new string('n', 120)).Outcome);
    }

    [Fact]
    public async Task Edit_changes_the_target_and_hands_back_the_old_command()
    {
        var first = Target("first.exe");
        var second = Target("second.exe");
        var editor = Editor();
        editor.AddShortcut(first, "--a", "Tool");

        var result = await editor.EditShortcutAsync(Entry("Tool.lnk"), second, "--b");

        Assert.Equal(StartupFolderOutcome.Done, result.Outcome);
        Assert.Equal(second, StartMenuShortcuts.Read(Path.Combine(_folder, "Tool.lnk"))?.Target, ignoreCase: true);
        Assert.Equal(first, result.Undo?.Target, ignoreCase: true);
        Assert.Equal("--a", result.Undo?.Arguments);
    }

    [Fact]
    public async Task Edit_of_an_exe_entry_is_refused_and_leaves_the_file_alone()
    {
        File.WriteAllText(Path.Combine(_folder, "Tool.exe"), "binary");

        var result = await Editor().EditShortcutAsync(Entry("Tool.exe"), Target(), null);

        Assert.Equal(StartupFolderOutcome.Refused, result.Outcome);
        Assert.Equal("binary", File.ReadAllText(Path.Combine(_folder, "Tool.exe")));
    }

    [Fact]
    public async Task Rename_keeps_the_extension_and_moves_a_disabled_switch_with_the_file()
    {
        var disabled = StartupApprovedCodec.Encode(false, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc));
        Editor().AddShortcut(Target(), null, "Old");
        using (var key = Registry.CurrentUser.CreateSubKey(_rootPath + @"\" + ApprovedFolder, writable: true))
            key.SetValue("Old.lnk", disabled, RegistryValueKind.Binary);

        var result = await Editor().RenameAsync(Entry("Old.lnk"), "New.lnk");

        Assert.Equal(StartupFolderOutcome.Done, result.Outcome);
        Assert.False(File.Exists(Path.Combine(_folder, "Old.lnk")));
        Assert.True(File.Exists(Path.Combine(_folder, "New.lnk")));
        using var read = Registry.CurrentUser.OpenSubKey(_rootPath + @"\" + ApprovedFolder, writable: false)!;
        Assert.Equal(disabled, read.GetValue("New.lnk") as byte[]);
        Assert.Null(read.GetValue("Old.lnk"));
        Assert.Single(_backups);
    }

    [Fact]
    public async Task Rename_is_refused_without_an_undo_copy_of_the_switches_and_changes_nothing()
    {
        Editor().AddShortcut(Target(), null, "Old");
        using (var key = Registry.CurrentUser.CreateSubKey(_rootPath + @"\" + ApprovedFolder, writable: true))
            key.SetValue("Old.lnk", StartupApprovedCodec.Encode(false, DateTime.UtcNow), RegistryValueKind.Binary);

        _backupSucceeds = false;
        var result = await Editor().RenameAsync(Entry("Old.lnk"), "New.lnk");

        Assert.Equal(StartupFolderOutcome.Failed, result.Outcome);
        Assert.True(File.Exists(Path.Combine(_folder, "Old.lnk")));
    }

    [Theory]
    [InlineData(@"..\New.lnk")]
    [InlineData("New.exe")]
    [InlineData("New")]
    [InlineData("old.LNK")]
    [InlineData("Taken.lnk.")]
    public async Task Rename_refuses_a_new_name_that_leaves_the_folder_or_changes_the_type(string newName)
    {
        Editor().AddShortcut(Target(), null, "Old");

        var result = await Editor().RenameAsync(Entry("Old.lnk"), newName);

        Assert.Equal(StartupFolderOutcome.Refused, result.Outcome);
        Assert.True(File.Exists(Path.Combine(_folder, "Old.lnk")));
    }

    [Fact]
    public async Task Rename_never_replaces_a_file_that_exists()
    {
        var editor = Editor();
        editor.AddShortcut(Target(), null, "Old");
        editor.AddShortcut(Target(), null, "Taken");

        var result = await editor.RenameAsync(Entry("Old.lnk"), "Taken.lnk");

        Assert.Equal(StartupFolderOutcome.Refused, result.Outcome);
        Assert.True(File.Exists(Path.Combine(_folder, "Old.lnk")));
    }

    [Fact]
    public async Task Delete_goes_through_the_recycle_seam_and_keeps_the_file_and_switch_when_it_fails()
    {
        Editor().AddShortcut(Target(), null, "Gone");
        var path = Path.Combine(_folder, "Gone.lnk");

        var failed = await Editor(recycleWorks: false).DeleteAsync(Entry("Gone.lnk"));

        Assert.Equal(StartupFolderOutcome.Failed, failed.Outcome);
        Assert.Equal([path], _recycled);
        Assert.True(File.Exists(path));

        var done = await Editor().DeleteAsync(Entry("Gone.lnk"));

        Assert.Equal(StartupFolderOutcome.Done, done.Outcome);
        Assert.Equal([path, path], _recycled);
        Assert.True(File.Exists(path)); // the fake recycle did not move it: the editor never deletes for good itself
    }

    [Fact]
    public async Task Delete_of_a_file_that_is_a_link_or_missing_is_refused()
    {
        var result = await Editor().DeleteAsync(Entry("Nothing.lnk"));

        Assert.Equal(StartupFolderOutcome.Refused, result.Outcome);
        Assert.Empty(_recycled);
    }

    [Fact]
    public async Task A_common_folder_edit_sends_only_names_the_target_and_the_caller_to_the_helper()
    {
        var admin = new FakeAdmin { Answer = Result(true) };
        var target = Target();

        var result = await Editor(admin).EditShortcutAsync(Entry("Chat.lnk", StartupLocation.StartupFolderCommon), target, "--min");

        Assert.Equal(StartupFolderOutcome.Done, result.Outcome);
        var sent = Assert.Single(admin.Sent);
        Assert.Equal(StartupFolderWorker.JobKind, sent.Kind);
        Assert.True(sent.Exclusive);
        using var doc = JsonDocument.Parse(sent.Payload);
        var item = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal("edit", item.GetProperty("action").GetString());
        Assert.Equal("Chat.lnk", item.GetProperty("name").GetString());
        Assert.Equal(target, item.GetProperty("target").GetString());
        Assert.Equal("S-1-5-21-1-2-3-1001", item.GetProperty("callerSid").GetString());
        Assert.Equal(5, item.EnumerateObject().Count());
    }

    [Fact]
    public async Task A_common_folder_edit_hands_back_the_old_command_read_before_the_helper_ran()
    {
        var first = Target("first.exe");
        StartMenuShortcuts.WriteLink(Path.Combine(_common, "Chat.lnk"), first, "--old", keepExisting: false);
        var admin = new FakeAdmin { Answer = Result(true) };

        var result = await Editor(admin).EditShortcutAsync(Entry("Chat.lnk", StartupLocation.StartupFolderCommon), Target("second.exe"), "--new");

        Assert.Equal(StartupFolderOutcome.Done, result.Outcome);
        Assert.Equal(first, result.Undo?.Target, ignoreCase: true);
        Assert.Equal("--old", result.Undo?.Arguments);
        Assert.Equal(StartupLocation.StartupFolderCommon, result.Undo?.Location);
        Assert.Equal("Chat.lnk", result.Undo?.Name);
    }

    [Fact]
    public async Task A_failed_common_folder_edit_offers_no_undo()
    {
        StartMenuShortcuts.WriteLink(Path.Combine(_common, "Chat.lnk"), Target("first.exe"), "--old", keepExisting: false);
        var admin = new FakeAdmin { Answer = Result(false) };

        var result = await Editor(admin).EditShortcutAsync(Entry("Chat.lnk", StartupLocation.StartupFolderCommon), Target("second.exe"), null);

        Assert.NotEqual(StartupFolderOutcome.Done, result.Outcome);
        Assert.Null(result.Undo);
    }

    [Fact]
    public async Task A_common_folder_request_that_fails_the_rules_never_raises_the_prompt()
    {
        var admin = new FakeAdmin();
        var editor = Editor(admin);
        var common = Entry("Chat.lnk", StartupLocation.StartupFolderCommon);

        Assert.Equal(StartupFolderOutcome.Refused, (await editor.EditShortcutAsync(common, @"\\server\share\x.exe", null)).Outcome);
        Assert.Equal(StartupFolderOutcome.Refused, (await editor.RenameAsync(common, @"..\x.lnk")).Outcome);
        Assert.Equal(StartupFolderOutcome.Refused, (await editor.DeleteAsync(Entry(@"..\x.lnk", StartupLocation.StartupFolderCommon))).Outcome);
        Assert.Empty(admin.Sent);
    }

    [Fact]
    public async Task A_common_folder_edit_to_a_script_host_or_an_untrusted_argument_never_raises_the_prompt()
    {
        var admin = new FakeAdmin();
        var editor = Editor(admin);
        var common = Entry("Chat.lnk", StartupLocation.StartupFolderCommon);
        var host = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var untrusted = Path.Combine(_targets, "payload.ini");
        File.WriteAllText(untrusted, "x");

        Assert.Equal(StartupFolderOutcome.Refused, (await editor.EditShortcutAsync(common, host, "/c start")).Outcome);
        Assert.Equal(StartupFolderOutcome.Refused, (await editor.EditShortcutAsync(common, Target(), $"--config \"{untrusted}\"")).Outcome);
        Assert.Equal(StartupFolderOutcome.Refused, (await editor.EditShortcutAsync(common, Target(), "--url https://example.org/x")).Outcome);
        Assert.Empty(admin.Sent);
    }

    [Fact]
    public async Task A_users_own_folder_edit_is_not_limited_to_the_rules_of_the_common_folder()
    {
        var editor = Editor();
        editor.AddShortcut(Target("first.exe"), "--a", "Chat");

        var result = await editor.EditShortcutAsync(Entry("Chat.lnk"), Target(), "--url https://example.org/x");

        Assert.Equal(StartupFolderOutcome.Done, result.Outcome);
    }

    [Fact]
    public async Task A_common_folder_change_without_a_helper_needs_elevation()
    {
        var result = await Editor().DeleteAsync(Entry("Chat.lnk", StartupLocation.StartupFolderCommon));

        Assert.Equal(StartupFolderOutcome.NeedsElevation, result.Outcome);
    }

    [Fact]
    public async Task A_declined_prompt_and_a_refused_job_are_reported_apart()
    {
        var common = Entry("Chat.lnk", StartupLocation.StartupFolderCommon);

        var declined = await Editor(new FakeAdmin { Runs = false, WasDeclined = true }).DeleteAsync(common);
        var refused = await Editor(new FakeAdmin { Answer = Result(false, "no-such-entry") }).DeleteAsync(common);

        Assert.Equal(StartupFolderOutcome.Declined, declined.Outcome);
        Assert.Equal("AutostartNeedsAdminCancelled", declined.MessageKey);
        Assert.Equal(StartupFolderOutcome.Failed, refused.Outcome);
        Assert.Equal(StartupWorker.FailedKey, refused.MessageKey);
    }

    [Fact]
    public async Task A_common_delete_that_landed_in_another_accounts_bin_says_whose()
    {
        var admin = new FakeAdmin { Answer = Result(true, StartupFolderWorker.OtherAccountPrefix + @"PC\admin") };

        var result = await Editor(admin).DeleteAsync(Entry("Chat.lnk", StartupLocation.StartupFolderCommon));

        Assert.Equal(StartupFolderOutcome.Done, result.Outcome);
        Assert.Equal(StartupFolderEditor.RecycledOtherAccountKey, result.MessageKey);
        Assert.Equal(@"PC\admin", result.Account);
    }
}
