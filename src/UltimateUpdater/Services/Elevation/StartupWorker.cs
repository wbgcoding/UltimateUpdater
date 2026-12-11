using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using UltimateUpdater.Models;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// One change of the "autostart-change" job as it crosses the pipe. The wire carries only names and switches, never a
/// program, a command line or a file path: the worker re-derives everything it touches from these names itself.
/// </summary>
internal sealed record StartupChangeRequest
{
    public const string ApprovedSet = "approved-set";
    public const string ServiceStartType = "service-start-type";
    public const string ServiceStart = "service-start";
    public const string ServiceStop = "service-stop";
    public const string TaskEnabled = "task-enabled";
    public const string TaskDelete = "task-delete";
    public const string TaskRun = "task-run";

    public required string Action { get; init; }

    /// <summary>approved-set only: always "HKLM".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Hive { get; init; }

    /// <summary>approved-set only: the full StartupApproved subkey (Run, Run32 or StartupFolder below it).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Subkey { get; init; }

    /// <summary>approved-set: the value name; services: the service name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; init; }

    /// <summary>service-start-type only: Automatic, AutomaticDelayed, Manual or Disabled.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StartType { get; init; }

    /// <summary>task-*: the full task path.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Path { get; init; }

    /// <summary>service-stop only: the running dependents the user agreed to stop first.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Dependents { get; init; }
}

/// <summary>What the worker reads and changes, so validation and the order of work can be tested with a fake.</summary>
internal interface IStartupSystem
{
    /// <summary>Whether the HKLM Run list that a StartupApproved key governs holds a value of this name ("Run": Run or RunOnce; "Run32": the 32-bit Run).</summary>
    bool RunValueExists(string approvalKey, string name);

    /// <summary>Whether the common startup folder holds a file of exactly this name, as a direct child.</summary>
    bool CommonStartupFileExists(string name);

    /// <summary>The Type of the service from the registry, null when the service does not exist.</summary>
    int? ServiceType(string name);

    void WriteApproved(string approvalKey, string name, bool enabled);

    IStartupServiceControl Services { get; }

    IStartupTaskControl Tasks { get; }
}

/// <summary>
/// The "autostart-change" job inside the elevated worker: machine-wide startup switches, service start types and
/// third-party tasks. Every item is validated first and one bad item refuses the whole job. The worker never
/// starts a program, never deletes a Run value or a file, never touches a task under <c>\Microsoft\</c> beyond enabling
/// or disabling it, and refuses every critical service. The only thing a name from the pipe can reach is the
/// registry value, service or task of that exact name, and only when it already exists.
/// </summary>
internal static partial class StartupWorker
{
    internal const string ChangeKind = "autostart-change";
    internal const string SourceId = "autostart";

    /// <summary>The one lane every changing startup kind waits on, so a switch and a folder edit never run together.</summary>
    internal const string LaneName = "autostart";
    internal const int MaxItems = 50;
    internal const int MaxNameLength = 260;
    internal const int MaxServiceNameLength = 256;
    internal const int MaxDependents = 20;
    private const string OwnTaskPrefix = "UltimateUpdater ";
    private const string MicrosoftTasks = @"\Microsoft\";

    private static readonly string[] ProtectedTaskPrefixes =
    [
        @"\Microsoft\Windows\Windows Defender\", @"\Microsoft\Windows\WindowsUpdate\",
        @"\Microsoft\Windows\UpdateOrchestrator\", @"\Microsoft\Windows\SystemRestore\",
    ];

    /// <summary>The Error text of a failed item; a resx key, the raw reason travels in Detail.</summary>
    internal const string FailedKey = "AutostartChangeFailed";

    /// <summary>Test seam: replaces the real registry, SCM and Task Scheduler.</summary>
    internal static readonly AsyncLocal<IStartupSystem?> SystemForTest = new();

    internal static bool IsStartupKind(string kind) => kind is ChangeKind or StartupFolderWorker.JobKind;

    private static readonly HashSet<string> ApprovedKeys = new(StringComparer.Ordinal) { "Run", "Run32", "StartupFolder" };

    internal const string ApprovedPrefix = StartupAppReader.ApprovedRoot + @"\";

    /// <summary>
    /// The items of a payload, or a refusal reason when the payload is not exactly a list of at most 50 known
    /// items. Strict: an unknown property, a wrong type or a missing field refuses the whole job.
    /// </summary>
    internal static (IReadOnlyList<StartupChangeRequest>? Items, string? Refusal) Parse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Array)
            return (null, "payload-not-a-list");

        var length = payload.GetArrayLength();
        if (length == 0)
            return (null, "empty");

        if (length > MaxItems)
            return (null, "too-many-items");

        var items = new List<StartupChangeRequest>(length);
        foreach (var element in payload.EnumerateArray())
        {
            if (ParseItem(element) is not { } item)
                return (null, $"item-{items.Count}-malformed");

            items.Add(item);
        }

        return (items, null);
    }

    private static StartupChangeRequest? ParseItem(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        string? action = null, hive = null, subkey = null, name = null, startType = null, path = null;
        bool? enabled = null;
        List<string>? dependents = null;
        foreach (var property in element.EnumerateObject())
        {
            var value = property.Value;
            switch (property.Name)
            {
                case "action" when value.ValueKind == JsonValueKind.String:
                    action = value.GetString();
                    break;
                case "hive" when value.ValueKind == JsonValueKind.String:
                    hive = value.GetString();
                    break;
                case "subkey" when value.ValueKind == JsonValueKind.String:
                    subkey = value.GetString();
                    break;
                case "name" when value.ValueKind == JsonValueKind.String:
                    name = value.GetString();
                    break;
                case "startType" when value.ValueKind == JsonValueKind.String:
                    startType = value.GetString();
                    break;
                case "path" when value.ValueKind == JsonValueKind.String:
                    path = value.GetString();
                    break;
                case "enabled" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    enabled = value.GetBoolean();
                    break;
                case "dependents" when value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= MaxDependents:
                    dependents = [];
                    foreach (var dependent in value.EnumerateArray())
                    {
                        if (dependent.ValueKind != JsonValueKind.String)
                            return null;

                        dependents.Add(dependent.GetString() ?? string.Empty);
                    }

                    break;
                default:
                    return null;
            }
        }

        return action is null
            ? null
            : new StartupChangeRequest
            {
                Action = action, Hive = hive, Subkey = subkey, Name = name, Enabled = enabled,
                StartType = startType, Path = path, Dependents = dependents,
            };
    }

    /// <summary>
    /// Why an item must not be applied, or null when it is allowed. Reads (the registry, the SCM, the Task Scheduler)
    /// but changes nothing. The reason is a short fixed code, never text from the payload.
    /// </summary>
    internal static string? Validate(StartupChangeRequest item, IStartupSystem system)
    {
        switch (item.Action)
        {
            case StartupChangeRequest.ApprovedSet:
                return ValidateApproved(item, system);
            case StartupChangeRequest.ServiceStartType:
                if (item.Hive is not null || item.Subkey is not null || item.Path is not null || item.Enabled is not null
                    || item.Dependents is not null || !Enum.TryParse<StartupServiceStartType>(item.StartType, out var type)
                    || !Enum.IsDefined(type) || item.StartType != type.ToString())
                {
                    return "start-type";
                }

                return ValidateService(item.Name, system);
            case StartupChangeRequest.ServiceStart:
                return NoExtras(item, allowDependents: false) ?? ValidateService(item.Name, system);
            case StartupChangeRequest.ServiceStop:
                return NoExtras(item, allowDependents: true) ?? ValidateService(item.Name, system) ?? ValidateDependents(item, system);
            case StartupChangeRequest.TaskEnabled:
                return item.Enabled is null || item.Name is not null || item.StartType is not null || item.Hive is not null
                    || item.Subkey is not null || item.Dependents is not null
                    ? "task-fields"
                    : ValidateTask(item.Path, system, allowMicrosoft: true, disabling: item.Enabled == false);
            case StartupChangeRequest.TaskDelete or StartupChangeRequest.TaskRun:
                return item.Enabled is not null || item.Name is not null || item.StartType is not null || item.Hive is not null
                    || item.Subkey is not null || item.Dependents is not null
                    ? "task-fields"
                    : ValidateTask(item.Path, system, allowMicrosoft: false);
            default:
                return "unknown-action";
        }
    }

    private static string? NoExtras(StartupChangeRequest item, bool allowDependents) =>
        item.Hive is not null || item.Subkey is not null || item.Path is not null || item.Enabled is not null
        || item.StartType is not null || (!allowDependents && item.Dependents is not null)
            ? "service-fields"
            : null;

    private static string? ValidateApproved(StartupChangeRequest item, IStartupSystem system)
    {
        if (item.Enabled is null || item.Path is not null || item.StartType is not null || item.Dependents is not null)
            return "approved-fields";

        // Only the machine hive: a value of the signed-in account is changed unelevated, never by this process.
        if (!string.Equals(item.Hive, "HKLM", StringComparison.Ordinal))
            return "hive";

        if (item.Subkey is null || !item.Subkey.StartsWith(ApprovedPrefix, StringComparison.OrdinalIgnoreCase)
            || ApprovedKeyOf(item) is not { } key)
        {
            return "subkey";
        }

        if (!IsPlainValueName(item.Name))
            return "name";

        // The matching entry must exist right now; this job cannot create an approval for something that is not there.
        var exists = key == "StartupFolder"
            ? system.CommonStartupFileExists(item.Name!)
            : system.RunValueExists(key, item.Name!);
        return exists ? null : "no-such-entry";
    }

    /// <summary>The key below the approval root, "Run", "Run32" or "StartupFolder", or null for anything else.</summary>
    internal static string? ApprovedKeyOf(StartupChangeRequest item)
    {
        if (item.Subkey is null || !item.Subkey.StartsWith(ApprovedPrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var key = item.Subkey[ApprovedPrefix.Length..];
        return ApprovedKeys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPlainValueName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && !name.Contains('\\') && !name.Any(char.IsControl);

    internal static string? ValidateService(string? name, IStartupSystem system)
    {
        if (name is not { Length: > 0 and <= MaxServiceNameLength } || name.Any(c => char.IsControl(c) || c is '\\' or '/'))
            return "service-name";

        if (CriticalServices.Names.Contains(name))
            return "service-critical";

        if (string.Equals(name, AutomationService.Name, StringComparison.OrdinalIgnoreCase))
            return "service-own";

        if (system.ServiceType(name) is not { } type)
            return "no-such-service";

        // Drivers and file system drivers are never startup services of this list.
        return ServiceReader.IsSupportedServiceType(type) ? null : "service-type";
    }

    /// <summary>
    /// A stop refuses when a dependent is running that the payload did not list, or when any dependent is critical or
    /// the app's own service. The check reads the SCM now; the dependents the payload lists only agree to the stop.
    /// </summary>
    private static string? ValidateDependents(StartupChangeRequest item, IStartupSystem system)
    {
        IReadOnlyList<string> running;
        try
        {
            running = system.Services.RunningDependents(item.Name!);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "dependents-unreadable";
        }

        return CheckDependents(item, running);
    }

    /// <summary>
    /// The verdict on one reading of the running dependents: critical or own refuses, one the payload did not list
    /// refuses. Shared by the validation and by the apply, which reads the set again and must never stop one that
    /// started in between.
    /// </summary>
    private static string? CheckDependents(StartupChangeRequest item, IReadOnlyList<string> running)
    {
        var listed = new HashSet<string>(item.Dependents ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var dependent in running)
        {
            if (CriticalServices.Names.Contains(dependent)
                || string.Equals(dependent, AutomationService.Name, StringComparison.OrdinalIgnoreCase))
            {
                return "dependent-critical";
            }

            if (!listed.Contains(dependent))
                return "dependent-not-listed";
        }

        return null;
    }

    internal static string? ValidateTask(string? path, IStartupSystem system, bool allowMicrosoft, bool disabling = false)
    {
        if (!StartupTaskControl.IsValidTaskPath(path))
            return "task-path";

        var leaf = path[(path.LastIndexOf('\\') + 1)..];
        if (leaf.StartsWith(OwnTaskPrefix, StringComparison.OrdinalIgnoreCase))
            return "task-own";

        // Defender scans and signature updates, Windows Update and its orchestrator and restore points keep the PC safe and
        // patched: switching one off is never offered, whatever the caller says.
        if (disabling && ProtectedTaskPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            return "task-protected";

        if (!allowMicrosoft && path.StartsWith(MicrosoftTasks, StringComparison.OrdinalIgnoreCase))
            return "task-microsoft";

        try
        {
            return system.Tasks.Exists(path) ? null : "no-such-task";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return "task-unreadable";
        }
    }

    public static async Task RunChangeJobAsync(
        JsonElement payload, StreamWriter writer, string jobId, LoggingService logging, CancellationToken cancellationToken)
    {
        var system = SystemForTest.Value ?? new StartupSystem();
        var (items, refusal) = Parse(payload);
        if (items is null)
        {
            logging.Warn($"Autostart change refused: {refusal}.");
            SendResult(writer, jobId, 0, success: false, detail: refusal);
            ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
            return;
        }

        // Every item is checked before any is applied; one bad item refuses the whole job.
        var reasons = items.Select(item => Validate(item, system)).ToList();
        if (reasons.Any(r => r is not null))
        {
            logging.Warn("Autostart change refused: an item did not pass validation.");
            for (var i = 0; i < items.Count; i++)
                SendResult(writer, jobId, i, success: false, detail: reasons[i] ?? "job-refused");

            ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
            return;
        }

        for (var i = 0; i < items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await Task.Run(() => Apply(items[i], system), cancellationToken);
                logging.Info($"Autostart change {items[i].Action} applied.");
                SendResult(writer, jobId, i, success: true, detail: null);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException
                                          or UnauthorizedAccessException or IOException or System.Security.SecurityException
                                          or ArgumentException or InvalidOperationException)
            {
                logging.Warn($"Autostart change {items[i].Action} failed: {ex.GetType().Name}.");
                SendResult(writer, jobId, i, success: false, detail: ex.Message);
            }
        }

        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
    }

    /// <summary>Applies one validated item. No process is started: a task is run by the Task Scheduler service under the task's own principal, which is the documented way to start a task and starts nothing from this process.</summary>
    internal static void Apply(StartupChangeRequest item, IStartupSystem system)
    {
        switch (item.Action)
        {
            case StartupChangeRequest.ApprovedSet:
                system.WriteApproved(ApprovedKeyOf(item)!, item.Name!, item.Enabled!.Value);
                break;
            case StartupChangeRequest.ServiceStartType:
                system.Services.SetStartType(item.Name!, Enum.Parse<StartupServiceStartType>(item.StartType!));
                break;
            case StartupChangeRequest.ServiceStart:
                system.Services.Start(item.Name!);
                break;
            case StartupChangeRequest.ServiceStop:
                // Dependents first. The set is read again here (one may have started since the validation) and judged by
                // the same rule: a dependent that is critical, the app's own or not listed stops the whole stop.
                var live = system.Services.RunningDependents(item.Name!);
                if (CheckDependents(item, live) is { } changed)
                    throw new InvalidOperationException(changed);

                foreach (var dependent in live)
                    system.Services.Stop(dependent);

                system.Services.Stop(item.Name!);
                break;
            case StartupChangeRequest.TaskEnabled:
                system.Tasks.SetEnabled(item.Path!, item.Enabled!.Value);
                break;
            case StartupChangeRequest.TaskDelete:
                system.Tasks.Delete(item.Path!);
                break;
            case StartupChangeRequest.TaskRun:
                system.Tasks.Run(item.Path!);
                break;
            default:
                throw new InvalidOperationException("unknown action");
        }
    }

    internal static void SendResult(StreamWriter writer, string jobId, int index, bool success, string? detail) =>
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage
        {
            Type = "result",
            SourceId = SourceId,
            ItemId = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Success = success,
            Error = success ? null : FailedKey,
            Detail = detail,
        });
}
