using System.Text;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The "autostart-folder" job inside the elevated worker against a fake folder: what it refuses before it touches
/// anything, and what it applies. Nothing real is read or changed.
/// </summary>
public class StartupFolderWorkerTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed class FakeFolder : IStartupFolderSystem
    {
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase) { "Chat.lnk", "Tool.exe", "Notes.url" };
        public HashSet<string> TrustedTargets { get; } = new(StringComparer.OrdinalIgnoreCase) { @"C:\Program Files\Chat\chat.exe" };
        public List<string> Calls { get; } = [];
        public bool RecycleWorks { get; set; } = true;
        public (string Sid, string Name) CurrentAccount { get; set; } = ("S-1-5-21-1-2-3-500", @"PC\admin");

        public string? ResolveFile(string name) => Files.Contains(name) ? @"C:\ProgramData\Startup\" + name : null;

        public bool NameTaken(string name) => Files.Contains(name);

        public bool IsTrustedTarget(string target) => TrustedTargets.Contains(target);

        public void EditLink(string path, string target, string arguments) => Calls.Add($"edit {Path.GetFileName(path)} {target} [{arguments}]");

        public void Rename(string path, string newName) => Calls.Add($"rename {Path.GetFileName(path)} {newName}");

        public bool Recycle(string path)
        {
            Calls.Add("recycle " + Path.GetFileName(path));
            return RecycleWorks;
        }
    }

    private static object Edit(string name = "Chat.lnk", string target = @"C:\Program Files\Chat\chat.exe", string arguments = "--min") =>
        new { action = "edit", name, target, arguments };

    private static async Task<List<InstallProgressMessage>> Run(FakeFolder system, params object[] items) =>
        await RunPayload(system, JsonSerializer.SerializeToElement(items, Json));

    private static async Task<List<InstallProgressMessage>> RunPayload(FakeFolder system, JsonElement payload)
    {
        var buffer = new MemoryStream();
        var writer = new StreamWriter(buffer, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        StartupFolderWorker.SystemForTest.Value = system;
        try
        {
            await StartupFolderWorker.RunJobAsync(payload, writer, "job", new LoggingService(), CancellationToken.None);
        }
        finally
        {
            StartupFolderWorker.SystemForTest.Value = null;
        }

        buffer.Position = 0;
        var lines = new StreamReader(buffer).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return lines.Select(line =>
            JsonSerializer.Deserialize<InstallProgressMessage>(JsonDocument.Parse(line).RootElement.GetProperty("payload").GetRawText(), Json)!).ToList();
    }

    private static string Detail(List<InstallProgressMessage> messages) =>
        messages.Single(m => m.Type == "result").Detail ?? "ok";

    [Fact]
    public async Task A_valid_edit_is_applied_to_the_file_the_worker_resolved_itself()
    {
        var system = new FakeFolder();

        var messages = await Run(system, Edit());

        Assert.Equal([@"edit Chat.lnk C:\Program Files\Chat\chat.exe [--min]"], system.Calls);
        Assert.True(messages.Single(m => m.Type == "result").Success);
        Assert.Equal("done", messages[^1].Type);
    }

    [Theory]
    [InlineData(@"..\Chat.lnk")]
    [InlineData(@"sub\Chat.lnk")]
    [InlineData("../Chat.lnk")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("Chat.txt")]
    [InlineData("desktop.ini")]
    [InlineData("..")]
    [InlineData("")]
    public async Task A_name_that_is_not_a_plain_startup_file_name_is_refused(string name)
    {
        var system = new FakeFolder();

        var messages = await Run(system, new { action = "delete", name });

        Assert.Equal("name", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_file_that_is_not_in_the_common_folder_is_refused()
    {
        var system = new FakeFolder();

        var messages = await Run(system, new { action = "delete", name = "Other.lnk" });

        Assert.Equal("no-such-entry", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task Two_items_in_one_job_are_refused_whole()
    {
        var system = new FakeFolder();

        var messages = await Run(system, Edit(), new { action = "delete", name = "Chat.lnk" });

        Assert.Equal("too-many-items", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_target_in_a_location_users_can_write_is_refused()
    {
        var system = new FakeFolder();

        var messages = await Run(system, Edit(target: @"C:\Users\Public\evil.exe"));

        Assert.Equal("target-not-trusted", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe")]
    [InlineData(@"C:\Program Files\PowerShell\7\pwsh.exe")]
    [InlineData(@"C:\Windows\System32\wscript.exe")]
    [InlineData(@"C:\Windows\System32\cscript.exe")]
    [InlineData(@"C:\Windows\System32\mshta.exe")]
    [InlineData(@"C:\Windows\System32\rundll32.exe")]
    [InlineData(@"C:\Windows\System32\regsvr32.exe")]
    [InlineData(@"C:\Windows\System32\msiexec.exe")]
    [InlineData(@"C:\Windows\System32\conhost.exe")]
    [InlineData(@"C:\Windows\System32\forfiles.exe")]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"C:\Windows\System32\bash.exe")]
    [InlineData(@"C:\Windows\System32\CMD.EXE")]
    [InlineData(@"C:\Program Files\Chat\run.vbs")]
    [InlineData(@"C:\Program Files\Chat\run.ps1")]
    [InlineData(@"C:\Program Files\Chat\setup.msi")]
    [InlineData(@"C:\Program Files\Git\usr\bin\sh.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\zsh.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\mintty.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\git-bash.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\AutoHotkey64.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\csc.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\vbc.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\jsc.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\msxsl.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\mavinject.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\atbroker.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\esentutl.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\expand.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\extrac32.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\xwizard.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\ttdinject.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\finger.exe")]
    [InlineData(@"C:\Program Files\Git\usr\bin\winrm.exe")]
    public async Task A_shell_script_host_or_loader_is_refused_as_the_target_even_in_a_trusted_place(string target)
    {
        var system = new FakeFolder();
        system.TrustedTargets.Add(target);

        var messages = await Run(system, Edit(target: target, arguments: ""));

        Assert.Equal("target-host", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\WINDOW~1\v1.0\POWERS~1.EXE")]
    [InlineData(@"C:\PROGRA~1\Chat\chat.exe")]
    [InlineData(@"C:\Windows\System32\cmd.exe::$DATA")]
    [InlineData(@"C:\Program Files\Chat\chat.exe:evil")]
    public async Task A_short_name_or_a_stream_spelling_is_refused_as_the_target(string target)
    {
        var system = new FakeFolder();
        system.TrustedTargets.Add(target);

        var messages = await Run(system, Edit(target: target, arguments: ""));

        Assert.Equal("target", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData(@"/c C:\Users\Public\x.bat")]
    [InlineData(@"-File C:\Users\Public\x.ps1")]
    [InlineData(@"--cfg=C:\Users\Public\x.ini")]
    [InlineData(@"/x:C:\Users\Public\x")]
    [InlineData(@"""C:\Users\Public\x y.exe"" --go")]
    [InlineData("http://evil.example/x.exe")]
    [InlineData("--url=https://evil.example/x")]
    [InlineData("file:///C:/Users/Public/x")]
    [InlineData(@"\\server\share\x.exe")]
    [InlineData(@"..\x.exe")]
    [InlineData(@"sub\x.dll")]
    [InlineData(@"%TEMP%\x.exe")]
    [InlineData("%APPDATA%")]
    [InlineData("C:/Users/Public/x.exe")]
    [InlineData(@"C:\Program Files\Chat\..\..\Users\Public\x.exe")]
    [InlineData("/tmp/x")]
    [InlineData(@"--a,C:\Users\Public\x")]
    public async Task An_argument_that_names_a_place_that_is_not_a_trusted_file_is_refused(string arguments)
    {
        var system = new FakeFolder();

        var messages = await Run(system, Edit(arguments: arguments));

        Assert.Equal("arguments-not-trusted", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("--min")]
    [InlineData("/min")]
    [InlineData("--mode=tray --delay 5")]
    [InlineData("--a,b;c")]
    [InlineData(@"-config ""C:\Program Files\Chat\conf.ini""")]
    [InlineData(@"--data=""C:\Program Files\Chat\conf.ini""")]
    public async Task Arguments_without_a_place_or_naming_a_trusted_file_are_applied(string arguments)
    {
        var system = new FakeFolder();
        system.TrustedTargets.Add(@"C:\Program Files\Chat\conf.ini");

        var messages = await Run(system, Edit(arguments: arguments));

        Assert.True(messages.Single(m => m.Type == "result").Success);
        Assert.Single(system.Calls);
    }

    [Theory]
    [InlineData(@"\\server\share\tool.exe")]
    [InlineData("tool.exe")]
    [InlineData(@"C:\Program Files\Chat\..\..\Users\x\tool.exe")]
    [InlineData("C:\\Program Files\\Chat\\chat.exe\"")]
    public async Task A_target_that_is_not_an_absolute_local_path_is_refused(string target)
    {
        var system = new FakeFolder();
        system.TrustedTargets.Add(target);

        var messages = await Run(system, Edit(target: target));

        Assert.Equal("target", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task An_edit_of_anything_but_a_shortcut_is_refused()
    {
        var system = new FakeFolder();

        var messages = await Run(system, Edit(name: "Tool.exe"));

        Assert.Equal("not-a-shortcut", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task An_edit_with_control_characters_or_too_long_arguments_is_refused()
    {
        var system = new FakeFolder();

        Assert.Equal("arguments", Detail(await Run(system, Edit(arguments: "a\r\nb"))));
        Assert.Equal("arguments", Detail(await Run(system, Edit(arguments: new string('x', 1025)))));
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData("Chat.exe")]
    [InlineData("Chat")]
    [InlineData(@"..\Chat2.lnk")]
    [InlineData("Chat.LNK.txt")]
    [InlineData("chat.lnk")]
    [InlineData("Tool.exe")]
    [InlineData("Notes.url")]
    public async Task A_rename_may_not_change_the_type_leave_the_folder_or_take_a_name_that_exists(string newName)
    {
        var system = new FakeFolder();

        var messages = await Run(system, new { action = "rename", name = "Chat.lnk", newName });

        Assert.Contains(Detail(messages), new[] { "new-name", "name-taken" });
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_rename_that_keeps_the_type_is_applied()
    {
        var system = new FakeFolder();

        var messages = await Run(system, new { action = "rename", name = "Chat.lnk", newName = "Chat Client.lnk" });

        Assert.Equal(["rename Chat.lnk Chat Client.lnk"], system.Calls);
        Assert.True(messages.Single(m => m.Type == "result").Success);
    }

    [Fact]
    public async Task Fields_that_do_not_belong_to_the_action_refuse_the_job()
    {
        var system = new FakeFolder();

        Assert.Equal("fields", Detail(await Run(system, new { action = "delete", name = "Chat.lnk", target = @"C:\Program Files\Chat\chat.exe" })));
        Assert.Equal("fields", Detail(await Run(system, new { action = "rename", name = "Chat.lnk", newName = "B.lnk", arguments = "x" })));
        Assert.Equal("unknown-action", Detail(await Run(system, new { action = "add", name = "Chat.lnk" })));
        Assert.Empty(system.Calls);
    }

    [Theory]
    [InlineData("""{"action":"delete","name":"Chat.lnk","path":"C:\\x"}""")]
    [InlineData("""{"action":"delete","name":"Chat.lnk","target":3}""")]
    [InlineData("""{"action":"delete"}""")]
    [InlineData("""[]""")]
    [InlineData("""{"action":"delete","name":"Chat.lnk"}""")]
    [InlineData("""["delete"]""")]
    public async Task A_malformed_payload_is_refused_without_a_change(string json)
    {
        var system = new FakeFolder();

        var messages = await RunPayload(system, JsonDocument.Parse(json).RootElement);

        Assert.False(messages.Single(m => m.Type == "result").Success);
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_delete_recycles_and_names_no_account_when_the_caller_is_the_worker_account()
    {
        var system = new FakeFolder();

        var messages = await Run(system, new { action = "delete", name = "Chat.lnk", callerSid = system.CurrentAccount.Sid });

        Assert.Equal(["recycle Chat.lnk"], system.Calls);
        Assert.Equal("ok", Detail(messages));
    }

    [Fact]
    public async Task A_delete_names_the_administrator_account_when_the_caller_is_another_account()
    {
        var system = new FakeFolder();

        var messages = await Run(system, new { action = "delete", name = "Chat.lnk", callerSid = "S-1-5-21-1-2-3-1001" });

        Assert.Equal(["recycle Chat.lnk"], system.Calls);
        Assert.Equal(StartupFolderWorker.OtherAccountPrefix + @"PC\admin", Detail(messages));
    }

    [Fact]
    public async Task A_caller_sid_that_is_not_spelled_like_one_is_refused()
    {
        var system = new FakeFolder();

        var messages = await Run(system, new { action = "delete", name = "Chat.lnk", callerSid = @"..\evil" });

        Assert.Equal("caller-sid", Detail(messages));
        Assert.Empty(system.Calls);
    }

    [Fact]
    public async Task A_recycle_that_did_not_move_the_file_is_reported_as_failed()
    {
        var system = new FakeFolder { RecycleWorks = false };

        var messages = await Run(system, new { action = "delete", name = "Chat.lnk" });

        var result = messages.Single(m => m.Type == "result");
        Assert.False(result.Success);
        Assert.Equal(StartupWorker.FailedKey, result.Error);
    }

    [Fact]
    public void The_kind_is_known_exclusive_and_shares_the_startup_lane()
    {
        var job = new ElevatedJob { Id = "1", Kind = StartupFolderWorker.JobKind, Exclusive = false };

        Assert.True(ElevatedWorker.IsRecognizedKind(StartupFolderWorker.JobKind));
        Assert.True(ElevatedWorker.IsExclusiveJob(job));
        Assert.True(StartupWorker.IsStartupKind(StartupFolderWorker.JobKind));
        Assert.False(UltimateUpdater.Services.BackgroundService.ViaServiceGate.Allows(
            StartupFolderWorker.JobKind, JsonDocument.Parse("[]").RootElement, default!, out _));
    }

    [Theory]
    [InlineData("C:\\Program Files\\Chat\\chat.exe", true)]
    [InlineData("C:\\Program Files\\Chat\\chat.exe ", false)]
    [InlineData("C:\\", false)]
    [InlineData("\\\\?\\C:\\x\\y.exe", false)]
    [InlineData("//server/share/x.exe", false)]
    public void The_target_spelling_rule_takes_only_absolute_local_drive_paths(string target, bool expected) =>
        Assert.Equal(expected, StartupFolderRules.IsValidTargetSpelling(target));
}
