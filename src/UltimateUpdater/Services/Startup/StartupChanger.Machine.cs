using System.Text.Json;
using Microsoft.Win32;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.Startup;

public enum StartupAdminOutcome
{
    /// <summary>Every item was applied.</summary>
    Done,

    /// <summary>The job ran and at least one item failed; <see cref="StartupAdminResult.Items"/> says which.</summary>
    SomeFailed,

    /// <summary>The user turned the administrator prompt down (resx key <c>AutostartNeedsAdminCancelled</c>).</summary>
    Declined,

    /// <summary>Nothing was sent or the helper refused the job; nothing changed.</summary>
    Failed,
}

/// <summary>One item's answer from the admin helper.</summary>
internal sealed record StartupAdminItemResult(bool Success, string? Detail);

internal sealed record StartupAdminResult(StartupAdminOutcome Outcome, IReadOnlyList<StartupAdminItemResult> Items)
{
    /// <summary>The resx key of the message that belongs to a result that is not <see cref="StartupAdminOutcome.Done"/>.</summary>
    public string? MessageKey => Outcome switch
    {
        StartupAdminOutcome.Done => null,
        StartupAdminOutcome.Declined => "AutostartNeedsAdminCancelled",
        _ => StartupWorker.FailedKey,
    };
}

/// <summary>The part of the elevated host the startup changer needs; a test replaces it.</summary>
internal interface IStartupAdminHost
{
    /// <summary>True when the user declined the prompt in this session.</summary>
    bool WasDeclined { get; }

    Task<bool> RunAsync(string kind, object payload, Func<string, bool> onLine, bool exclusive,
        ElevationSummary? summary, CancellationToken cancellationToken);
}

internal sealed class ElevatedStartupAdminHost(ElevatedHost host) : IStartupAdminHost
{
    public bool WasDeclined => host.WasDeclined;

    public Task<bool> RunAsync(string kind, object payload, Func<string, bool> onLine, bool exclusive,
        ElevationSummary? summary, CancellationToken cancellationToken) =>
        host.RunAsync(kind, payload, onLine, cancellationToken, exclusive: exclusive, background: false, summary: summary);
}

/// <summary>The machine-scope route of <see cref="StartupChanger"/>: what the admin helper is asked to do.</summary>
internal sealed partial class StartupChanger
{
    private static readonly JsonSerializerOptions WorkerJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// The change that switches a machine-scope entry on or off, or null for an entry this route does not handle.
    /// Run values and common startup files go through the HKLM StartupApproved key; a service is set to its
    /// <paramref name="serviceOn"/> start type (Automatic) or Disabled; a task is enabled or disabled.
    /// </summary>
    internal static StartupChangeRequest? SwitchRequest(StartupEntry entry, bool enabled, StartupServiceStartType serviceOn = StartupServiceStartType.Automatic)
    {
        switch (entry.Kind)
        {
            case StartupKind.Service when entry.ServiceName is { } service:
                return new StartupChangeRequest
                {
                    Action = StartupChangeRequest.ServiceStartType, Name = service,
                    StartType = (enabled ? serviceOn : StartupServiceStartType.Disabled).ToString(),
                };
            case StartupKind.Task when entry.TaskPath is { } path:
                return new StartupChangeRequest { Action = StartupChangeRequest.TaskEnabled, Path = path, Enabled = enabled };
            case StartupKind.App when entry.Scope == StartupScope.Machine:
                var key = entry.Location switch
                {
                    StartupLocation.RunMachine or StartupLocation.RunOnceMachine => "Run",
                    StartupLocation.RunMachine32 => "Run32",
                    StartupLocation.StartupFolderCommon => "StartupFolder",
                    _ => null,
                };
                return key is null
                    ? null
                    : new StartupChangeRequest
                    {
                        Action = StartupChangeRequest.ApprovedSet, Hive = "HKLM", Subkey = StartupWorker.ApprovedPrefix + key,
                        Name = entry.Name, Enabled = enabled,
                    };
            default:
                return null;
        }
    }

    internal static StartupChangeRequest? ServiceRequest(StartupEntry entry, string action, IReadOnlyList<string>? dependents = null) =>
        entry.Kind == StartupKind.Service && entry.ServiceName is { } service
        && action is StartupChangeRequest.ServiceStart or StartupChangeRequest.ServiceStop
            ? new StartupChangeRequest { Action = action, Name = service, Dependents = dependents }
            : null;

    /// <summary>The change that sets a service to the given start type, or null for an entry that is not a service.</summary>
    internal static StartupChangeRequest? StartTypeRequest(StartupEntry entry, StartupServiceStartType type) =>
        entry.Kind == StartupKind.Service && entry.ServiceName is { } service
            ? new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = service, StartType = type.ToString() }
            : null;

    /// <summary>The change that deletes a task, or null for an entry that is not a task.</summary>
    internal static StartupChangeRequest? TaskDeleteRequest(StartupEntry entry) =>
        entry.Kind == StartupKind.Task && entry.TaskPath is { } path
            ? new StartupChangeRequest { Action = StartupChangeRequest.TaskDelete, Path = path }
            : null;

    internal static StartupChangeRequest? TaskRunRequest(StartupEntry entry) =>
        entry.Kind == StartupKind.Task && entry.TaskPath is { } path
            ? new StartupChangeRequest { Action = StartupChangeRequest.TaskRun, Path = path }
            : null;

    /// <summary>
    /// Sends the changes to the admin helper in one job. The registry keys the helper will change are saved to an
    /// undo file first, from here (the helper writes no file); without that copy nothing is sent.
    /// </summary>
    public async Task<StartupAdminResult> ApplyAdminAsync(
        IReadOnlyList<StartupChangeRequest> requests, CancellationToken cancellationToken = default)
    {
        if (_admin is null || requests.Count == 0 || requests.Count > StartupWorker.MaxItems)
            return Failed();

        var roots = UndoRoots(requests, out var complete);
        if (!complete)
        {
            _logging.Warn("Startup: the key of a service to change could not be located for the undo copy; nothing was sent.");
            return Failed();
        }


        // A service key is saved with its own values only: a standard user cannot read every subkey of it, and the
        // change touches nothing below it. A key the backup skipped is as bad as no backup: nothing is sent.
        var serviceRoots = roots.Where(r => r.Contains(@"\Services\", StringComparison.OrdinalIgnoreCase)).ToList();
        var treeRoots = roots.Except(serviceRoots).ToList();
        foreach (var (group, save) in new[] { (treeRoots, _backup), (serviceRoots, _backupValues) })
        {
            if (group.Count == 0)
                continue;

            var backup = await save(group, cancellationToken);
            if (backup is null || group.Any(r => !backup.ExportedRoots.Contains(r, StringComparer.OrdinalIgnoreCase)))
            {
                _logging.Warn("Startup: the undo copy of the keys to change could not be written; nothing was sent.");
                return Failed();
            }
        }

        var results = new StartupAdminItemResult?[requests.Count];
        var summary = new ElevationSummary(0, 0, 0, requests.Count);
        var ran = await _admin.RunAsync(StartupWorker.ChangeKind, requests, line =>
        {
            InstallProgressMessage? message = null;
            try
            {
                message = JsonSerializer.Deserialize<InstallProgressMessage>(line, WorkerJson);
            }
            catch (JsonException)
            {
                // a malformed worker line is ignored, never fatal
            }

            if (message is { Type: "result", SourceId: StartupWorker.SourceId }
                && int.TryParse(message.ItemId, out var index) && index >= 0 && index < results.Length)
            {
                results[index] = new StartupAdminItemResult(message.Success, message.Detail);
            }

            return message?.Type != "done";
        }, exclusive: true, summary, cancellationToken);

        if (!ran)
        {
            return _admin.WasDeclined
                ? new StartupAdminResult(StartupAdminOutcome.Declined, [])
                : Failed();
        }

        var items = results.Select(r => r ?? new StartupAdminItemResult(false, "no-answer")).ToList();
        var outcome = items.All(i => i.Success) ? StartupAdminOutcome.Done : StartupAdminOutcome.SomeFailed;
        return new StartupAdminResult(outcome, items);

        static StartupAdminResult Failed() => new(StartupAdminOutcome.Failed, []);
    }

    /// <summary>The registry keys a set of changes rewrites, in the shorthand the backup takes, only those that exist now.</summary>
    internal static IReadOnlyList<string> UndoRoots(IReadOnlyList<StartupChangeRequest> requests) => UndoRoots(requests, out _);

    /// <param name="complete">False when a service change cannot be tied to a control set; the caller then sends nothing.</param>
    internal static IReadOnlyList<string> UndoRoots(IReadOnlyList<StartupChangeRequest> requests, out bool complete)
    {
        complete = true;
        var roots = new List<string>();
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

        // CurrentControlSet is a symbolic link key and the backup refuses to read through a link, so the numbered
        // control set it points to (Select\Current) is saved instead: the very same key.
        string? controlSet = null;
        if (requests.Any(r => r.Action == StartupChangeRequest.ServiceStartType))
        {
            using var select = machine.OpenSubKey(@"SYSTEM\Select", writable: false);
            if (select?.GetValue("Current") is int current && current is > 0 and < 100)
                controlSet = "ControlSet" + current.ToString("000", System.Globalization.CultureInfo.InvariantCulture);
        }

        foreach (var request in requests)
        {
            if (request.Action == StartupChangeRequest.ServiceStartType && controlSet is null)
                complete = false;

            string? path = request.Action switch
            {
                StartupChangeRequest.ApprovedSet when StartupWorker.ApprovedKeyOf(request) is { } key =>
                    StartupAppReader.ApprovedRoot + @"\" + key,
                StartupChangeRequest.ServiceStartType when controlSet is not null && request.Name is { Length: > 0 } name
                    && !name.Contains('\\') && !name.Contains('/') =>
                    @"SYSTEM\" + controlSet + @"\Services\" + name,
                _ => null,
            };
            if (path is null || roots.Contains(@"HKLM\" + path, StringComparer.OrdinalIgnoreCase))
                continue;

            using var exists = machine.OpenSubKey(path, writable: false);
            if (exists is not null)
                roots.Add(@"HKLM\" + path);
        }

        return roots;
    }
}
