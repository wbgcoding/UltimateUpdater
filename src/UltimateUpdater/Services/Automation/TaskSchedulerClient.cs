using System.Runtime.InteropServices;
using System.Security.Principal;
using UltimateUpdater.Services.Platform;
using static UltimateUpdater.Services.Platform.ComLateBound;

namespace UltimateUpdater.Services.Automation;

/// <summary>One task of the app in the Task Scheduler root folder.</summary>
internal sealed record OwnTask(string Name, string? Xml);

/// <summary>The few Task Scheduler calls the app makes, behind an interface so the sync logic is tested with a fake.</summary>
internal interface ITaskSchedulerClient
{
    IReadOnlyList<OwnTask> ListOwn();

    bool Upsert(string name, string xml, out string? error);

    bool Delete(string name);
}

/// <summary>
/// Creates, lists and removes the app's own tasks through the late-bound <c>Schedule.Service</c> COM object, unelevated,
/// in the signed-in user's own name. Only tasks named <c>UltimateUpdater &lt;Kind&gt; &lt;user SID&gt;</c> are ever listed
/// or deleted, so a task of another program or another user is never touched. Every COM failure ends in
/// <c>false</c> and a log line with the HRESULT, never in a crash. Blocking COM: callers run it off the UI thread.
/// </summary>
internal sealed class TaskSchedulerClient : ITaskSchedulerClient
{
    internal const string NamePrefix = "UltimateUpdater ";
    private const string RootFolder = "\\";
    private const int CreateOrUpdate = 6;
    private const int InteractiveToken = 3;
    private const int IncludeHidden = 1;

    private readonly LoggingService? _logging;
    private readonly string _sid;

    public TaskSchedulerClient(LoggingService? logging = null, string? sid = null)
    {
        _logging = logging;
        _sid = sid ?? CurrentSid();
    }

    /// <summary>The current user's SID text.</summary>
    internal static string CurrentSid() =>
        WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("The current user has no SID.");

    /// <summary>
    /// <c>UltimateUpdater {Kind} {SID}</c> for a background job id, or null when the id is not one of the known shapes.
    /// Kind is Scan, Update, Cleanup-&lt;plan&gt;, Task-&lt;task&gt; or StartupGuard.
    /// </summary>
    internal static string? TaskName(string jobId, string sid)
    {
        var kind = jobId switch
        {
            "scan" => "Scan",
            "update" => "Update",
            "startup-guard" => "StartupGuard",
            _ when jobId.StartsWith("cleanup-", StringComparison.Ordinal) && AutomationTaskXml.IsSafeId(jobId["cleanup-".Length..]) =>
                "Cleanup-" + jobId["cleanup-".Length..],
            _ when jobId.StartsWith("task-", StringComparison.Ordinal) && AutomationTaskXml.IsSafeId(jobId["task-".Length..]) =>
                "Task-" + jobId["task-".Length..],
            _ => null,
        };

        return kind is null ? null : $"{NamePrefix}{kind} {sid}";
    }

    /// <summary>True for a name this app owns for <paramref name="sid"/>.</summary>
    internal static bool IsOwnName(string name, string sid) =>
        name.StartsWith(NamePrefix, StringComparison.Ordinal) && name.EndsWith(" " + sid, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<OwnTask> ListOwn()
    {
        var found = new List<OwnTask>();
        try
        {
            using var com = new ComScope();
            var folder = Open(com);
            if (folder is null)
                return found;

            var tasks = com.Track(Invoke(folder, "GetTasks", IncludeHidden));
            var count = Convert.ToInt32(GetProperty(tasks, "Count") ?? 0);

            // The collection is 1-based.
            for (var index = 1; index <= count; index++)
            {
                var task = com.Track(InvokeGetItem(tasks, index));
                if (GetProperty(task, "Name") is not string name || !IsOwnName(name, _sid))
                    continue;

                found.Add(new OwnTask(name, GetProperty(task, "Xml") as string));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or MissingMemberException or InvalidComObjectException)
        {
            Fail("listing the tasks", ex);
        }

        return found;
    }

    public bool Upsert(string name, string xml, out string? error)
    {
        error = null;
        if (!IsOwnName(name, _sid))
        {
            error = "The task name is not one of the app's own.";
            return false;
        }

        try
        {
            using var com = new ComScope();
            var folder = Open(com);
            if (folder is null)
            {
                error = "The Task Scheduler is not available.";
                return false;
            }

            com.Track(Invoke(folder, "RegisterTask", name, xml, CreateOrUpdate, null, null, InteractiveToken));
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or MissingMemberException or InvalidComObjectException)
        {
            error = Describe(ex);
            Fail($"registering '{name}'", ex);
            return false;
        }
    }

    public bool Delete(string name)
    {
        if (!IsOwnName(name, _sid))
            return false;

        try
        {
            using var com = new ComScope();
            var folder = Open(com);
            if (folder is null)
                return false;

            Invoke(folder, "DeleteTask", name, 0);
            return true;
        }
        catch (COMException ex) when ((uint)ex.HResult == 0x80070002)
        {
            // Already gone: the goal of the call.
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or MissingMemberException or InvalidComObjectException)
        {
            Fail($"deleting '{name}'", ex);
            return false;
        }
    }

    private static object? Open(ComScope com)
    {
        var service = com.Track(CreateComObject("Schedule.Service"));
        if (service is null)
            return null;

        Invoke(service, "Connect");
        return com.Track(Invoke(service, "GetFolder", RootFolder));
    }

    private static string Describe(Exception ex) =>
        ex is COMException com ? $"0x{(uint)com.HResult:X8} {com.Message}" : ex.Message;

    private void Fail(string what, Exception ex) =>
        _logging?.Warn($"Task Scheduler: {what} failed ({Describe(ex)}).");
}
