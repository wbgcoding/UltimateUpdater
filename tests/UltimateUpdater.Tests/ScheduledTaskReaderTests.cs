using System.IO;
using System.Security.Principal;
using UltimateUpdater.Services.Startup;
using static UltimateUpdater.Services.Platform.ComLateBound;

namespace UltimateUpdater.Tests;

public class ScheduledTaskReaderLogicTests
{
    private const string OwnExe = @"C:\Program Files\Example\app.exe";
    private const string Sid = "S-1-5-21-1-2-3-1001";

    [Fact]
    public async Task Denied_tasks_and_folders_are_counted_and_other_rows_are_preserved()
    {
        const string ownName = "UltimateUpdater Scan S-1-5-21-1-2-3-1001";
        var task = new RegisteredTask($@"\{ownName}", ownName, () => new Definition(
            new Items(new Handler(), new Exec(OwnExe, "--quiet"),
                new Exec(@"C:\other.exe", "")),
            new Items(new Trigger(8), new Trigger(9), new Trigger(2), new Trigger(11))));
        var denied = new Folder(@"\Denied", Denied, Denied);
        var allowed = new Folder(@"\Allowed", () => new Items());
        var root = new Folder(@"\", () => new Items(new RegisteredTask(@"\DeniedTask", "DeniedTask", Denied), task),
            () => new Items(denied, allowed));
        var reader = Reader(path => path switch
        {
            @"\" => root,
            @"\Denied" => denied,
            @"\Allowed" => allowed,
            _ => throw new InvalidOperationException("Unexpected folder."),
        });

        var result = await reader.ReadAsync();

        Assert.Equal(2, result.UnreadableCount);
        Assert.False(result.TimedOut);
        var entry = Assert.Single(result.Entries);
        Assert.Equal(task.Path, entry.TaskPath);
        Assert.Equal("task:task:" + task.Path.ToLowerInvariant(), entry.Id);
        Assert.Equal(ownName, entry.DisplayName);
        Assert.True(entry.IsOwn);
        Assert.True(entry.Locked);
        Assert.True(entry.Enabled);
        Assert.Equal(StartupTaskState.Ready, entry.TaskState);
        Assert.Null(entry.LastRun);
        Assert.Equal(task.NextRunTime, entry.NextRun);
        Assert.Equal(StartupTaskRunLevel.Highest, entry.RunLevel);
        Assert.Equal("Example", entry.Account);
        Assert.Equal("Fixture author", entry.Author);
        Assert.Equal("Fixture description", entry.Description);
        Assert.Equal(OwnExe, entry.ExecutablePath);
        Assert.Equal($"\"{OwnExe}\" --quiet", entry.Command);
        Assert.Equal(StartupTaskTriggers.Boot | StartupTaskTriggers.Logon | StartupTaskTriggers.Time |
            StartupTaskTriggers.Other, entry.Triggers);
    }

    [Fact]
    public async Task A_foreign_task_that_borrows_the_apps_name_is_neither_own_nor_locked()
    {
        var lookalike = new RegisteredTask(@"\Vendor\UltimateUpdater Sync", "UltimateUpdater Sync", () => new Definition(
            new Items(new Exec(@"C:\Vendor\sync.exe", "")), new Items(new Trigger(9))));
        var wrongExe = new RegisteredTask($@"\UltimateUpdater Scan {Sid}", $"UltimateUpdater Scan {Sid}", () => new Definition(
            new Items(new Exec(@"C:\Vendor\sync.exe", "")), new Items(new Trigger(9))));
        var vendor = new Folder(@"\Vendor", () => new Items(lookalike));
        var root = new Folder(@"\", () => new Items(wrongExe), () => new Items(vendor));
        var reader = Reader(path => path switch
        {
            @"\" => root,
            @"\Vendor" => vendor,
            _ => throw new InvalidOperationException("Unexpected folder."),
        });

        var result = await reader.ReadAsync();

        Assert.Equal(2, result.Entries.Count);
        Assert.All(result.Entries, entry =>
        {
            Assert.False(entry.IsOwn);
            Assert.False(entry.Locked);
        });
    }

    [Fact]
    public async Task A_task_without_an_exec_action_has_a_localized_handler_label()
    {
        var task = new RegisteredTask(@"\Handler", "Handler", () => new Definition(new Items(new Handler()), new Items()));
        var reader = Reader(_ => new Folder(@"\", () => new Items(task)));

        var result = await reader.ReadAsync();

        var entry = Assert.Single(result.Entries);
        Assert.Null(entry.ExecutablePath);
        Assert.Equal(LocalizationService.Instance["StartupTaskComHandler"], entry.Command);
        Assert.False(entry.IsOwn);
    }

    [Fact]
    public async Task Deadline_returns_completed_rows_while_a_task_call_is_still_blocked()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new RegisteredTask(@"\Complete", "Complete", EmptyDefinition);
        var stalled = new RegisteredTask(@"\Stalled", "Stalled", () =>
        {
            entered.SetResult(true);
            release.Task.GetAwaiter().GetResult();
            return EmptyDefinition();
        });
        var reader = Reader(_ => new Folder(@"\", () => new Items(first, stalled)), TimeSpan.FromSeconds(2));

        var pending = reader.ReadAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(result.TimedOut);
            Assert.Equal(first.Path, Assert.Single(result.Entries).TaskPath);
        }
        finally
        {
            release.TrySetResult(true);
        }
    }

    private static ScheduledTaskReader Reader(Func<string, object> getFolder, TimeSpan? timeout = null) =>
        new(new LoggingService(_ => { }), () => new Scheduler(getFolder), timeout ?? TimeSpan.FromSeconds(10), OwnExe);

    private static object Denied() => throw new UnauthorizedAccessException();

    private static object EmptyDefinition() => new Definition(new Items(), new Items());

    public sealed class Scheduler(Func<string, object> getFolder)
    {
        public void Connect(object? server, object? user, object? domain, object? password)
        {
        }

        public object GetFolder(string path) => getFolder(path);
    }

    public sealed class Folder(string path, Func<object> tasks, Func<object>? folders = null)
    {
        public string Path => path;

        public object GetTasks(int flags)
        {
            Assert.Equal(1, flags);
            return tasks();
        }

        public object GetFolders(int flags) => folders?.Invoke() ?? new Items();
    }

    public sealed class Items(params object[] entries)
    {
        public int Count => entries.Length;
        public object this[int index] => entries[index-1];
    }

    public sealed class RegisteredTask(string path, string name, Func<object> definition)
    {
        public string Path => path;
        public string Name => name;
        public bool Enabled => true;
        public int State => 3;
        public DateTime LastRunTime => new(1899, 12, 30);
        public DateTime NextRunTime => new(2031, 1, 1);
        public object Definition => definition();
    }

    public sealed record Definition(Items Actions, Items Triggers)
    {
        public Registration RegistrationInfo { get; } = new();
        public Principal Principal { get; } = new();
    }

    public sealed record Registration(string Author = "Fixture author", string Description = "Fixture description");
    public sealed record Principal(int RunLevel = 1, string UserId = "Example");
    public sealed record Exec(string Path, string Arguments, int Type = 0);
    public sealed record Handler(int Type = 5);
    public sealed record Trigger(int Type);
}

[Trait("Layer", "Integration")]
public class ScheduledTaskReaderTests
{
    [Fact]
    public async Task Reads_accessible_Windows_tasks_even_when_some_folders_may_be_denied()
    {
        var result = await CreateReader().ReadAsync();

        Assert.Contains(result.Entries, entry =>
            entry.TaskPath?.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase) == true);
    }

    [Fact]
    public async Task A_registered_hidden_app_task_is_listed_as_own_and_locked()
    {
        using var objects = new ComScope();
        using var currentUser = WindowsIdentity.GetCurrent();
        var user = currentUser.User!.Value;
        var service = objects.Track(CreateComObject("Schedule.Service"))!;
        Invoke(service, "Connect", null, null, null, null);
        var root = objects.Track(Invoke(service, "GetFolder", @"\"))!;
        var definition = objects.Track(Invoke(service, "NewTask", 0))!;
        var settings = objects.Track(GetProperty(definition, "Settings"))!;
        SetProperty(settings, "Enabled", false);
        SetProperty(settings, "AllowDemandStart", false);
        SetProperty(settings, "Hidden", true);
        var principal = objects.Track(GetProperty(definition, "Principal"))!;
        SetProperty(principal, "UserId", user);
        SetProperty(principal, "LogonType", 3);
        SetProperty(principal, "RunLevel", 0);
        var actions = objects.Track(GetProperty(definition, "Actions"))!;
        var action = objects.Track(Invoke(actions, "Create", 0))!;
        var image = Path.Combine(Environment.SystemDirectory, "whoami.exe");
        SetProperty(action, "Path", image);
        var name = $"UltimateUpdater Task-readertest-{Guid.NewGuid():N}"[..48] + $" {user}";

        try
        {
            objects.Track(Invoke(root, "RegisterTaskDefinition", name, definition, 2, user, null, 3, null));
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80070005))
        {
            // Some Windows accounts can read the root but may not register a task there.
            return;
        }

        try
        {
            var result = await CreateReader(image).ReadAsync();
            var own = Assert.Single(result.Entries, entry => entry.TaskPath == $@"\{name}");
            Assert.True(own.IsOwn);
            Assert.True(own.Locked);
            Assert.False(own.Enabled);
            Assert.Null(own.LastRun);
            Assert.Equal(image, own.ExecutablePath, ignoreCase: true);
        }
        finally
        {
            Invoke(root, "DeleteTask", name, 0);
        }
    }

    private static ScheduledTaskReader CreateReader(string? ownExecutable = null) =>
        new(new LoggingService(_ => { }), () => CreateComObject("Schedule.Service"), TimeSpan.FromSeconds(20), ownExecutable);
}
