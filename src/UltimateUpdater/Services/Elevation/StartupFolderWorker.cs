using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// The one change of an "autostart-folder" job as it crosses the pipe: a file name inside the common startup folder and
/// what to do with it. The wire never carries the folder or any path of that folder's files: the worker asks the shell
/// for the folder itself. Only an edit carries a path (the new target), and that one is judged again by the worker.
/// </summary>
internal sealed record StartupFolderRequest
{
    public const string Edit = "edit";
    public const string Rename = "rename";
    public const string Delete = "delete";

    public required string Action { get; init; }

    /// <summary>The file name of the entry, a direct child of the common startup folder.</summary>
    public required string Name { get; init; }

    /// <summary>rename only: the new file name; the extension stays.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NewName { get; init; }

    /// <summary>edit only: the new target, an absolute local path in an administrator-only location.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; init; }

    /// <summary>edit only: the new argument line.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; init; }

    /// <summary>The SID of the account that asked. Used only to tell whether the recycle bin is another account's; never to allow anything.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CallerSid { get; init; }
}

/// <summary>What the worker reads and changes in the common startup folder, so validation can be tested with a fake.</summary>
internal interface IStartupFolderSystem
{
    /// <summary>
    /// The full path of an existing file of that exact name directly in the common startup folder, or null when there
    /// is none, the file or any folder above it is a link, or the shell cannot name the folder. Re-derived at every call.
    /// </summary>
    string? ResolveFile(string name);

    /// <summary>Whether anything of that name (any case) exists in the common startup folder.</summary>
    bool NameTaken(string name);

    /// <summary>Whether the target is an existing file of a local drive in a location only administrators can write.</summary>
    bool IsTrustedTarget(string target);

    /// <summary>Rewrites the target and arguments of a shortcut of the common folder and keeps everything else of it.</summary>
    void EditLink(string path, string target, string arguments);

    /// <summary>Renames the file and moves its StartupApproved value with it.</summary>
    void Rename(string path, string newName);

    /// <summary>Moves the file to the recycle bin of the account the worker runs as; false when it did not move.</summary>
    bool Recycle(string path);

    /// <summary>The account the worker runs as.</summary>
    (string Sid, string Name) CurrentAccount { get; }
}

/// <summary>
/// The "autostart-folder" job inside the elevated worker: edit, rename or recycle one entry of the common startup
/// folder (all users). It is the only job that writes a file besides the cleanup kinds. What it can reach is narrow:
/// a direct child of the folder that the shell names (never a path from the pipe), no link on the way, one item per job,
/// a recycle instead of a delete, an edited target only in an administrator-only location, a rename that keeps the
/// extension and never replaces a file. It starts no program. An edit refuses a shell, script host or loader as the
/// target and any argument that names a place which is not an administrator-only file, and the written link never
/// carries the "run as administrator" flag.
/// </summary>
internal static class StartupFolderWorker
{
    internal const string JobKind = "autostart-folder";

    /// <summary>The Detail prefix of a recycle that landed in another account's bin; the account name follows.</summary>
    internal const string OtherAccountPrefix = "other-account:";

    /// <summary>Test seam: replaces the real folder.</summary>
    internal static readonly AsyncLocal<IStartupFolderSystem?> SystemForTest = new();

    /// <summary>Parses the payload: exactly one known item, strictly; the reason when it is anything else.</summary>
    internal static (StartupFolderRequest? Item, string? Refusal) Parse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Array)
            return (null, "payload-not-a-list");

        var length = payload.GetArrayLength();
        if (length != 1)
            return (null, length == 0 ? "empty" : "too-many-items");

        return ParseItem(payload[0]) is { } item ? (item, null) : (null, "item-0-malformed");
    }

    private static StartupFolderRequest? ParseItem(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        string? action = null, name = null, newName = null, target = null, arguments = null, sid = null;
        foreach (var property in element.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
                return null;

            var value = property.Value.GetString();
            switch (property.Name)
            {
                case "action":
                    action = value;
                    break;
                case "name":
                    name = value;
                    break;
                case "newName":
                    newName = value;
                    break;
                case "target":
                    target = value;
                    break;
                case "arguments":
                    arguments = value;
                    break;
                case "callerSid":
                    sid = value;
                    break;
                default:
                    return null;
            }
        }

        return action is null || name is null
            ? null
            : new StartupFolderRequest
            {
                Action = action, Name = name, NewName = newName, Target = target, Arguments = arguments, CallerSid = sid,
            };
    }

    /// <summary>Why the item must not be applied, or null when it is allowed. Reads only; the reason is a fixed code.</summary>
    internal static string? Validate(StartupFolderRequest item, IStartupFolderSystem system)
    {
        if (item.CallerSid is not null && !IsSidSpelling(item.CallerSid))
            return "caller-sid";

        if (!StartupFolderRules.IsPlainName(item.Name) || StartupFolderRules.ExtensionOf(item.Name) is not { } extension)
            return "name";

        switch (item.Action)
        {
            case StartupFolderRequest.Edit:
                if (item.NewName is not null)
                    return "fields";

                if (!string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase))
                    return "not-a-shortcut";

                if (!StartupFolderRules.IsValidTargetSpelling(item.Target))
                    return "target";

                // A shell, script host or loader takes its work from the arguments, and an all-users entry would run
                // that for every account at sign-in: never a target here, whatever the arguments say.
                if (GenericHostPrograms.IsGenericHost(item.Target))
                    return "target-host";

                if (!StartupFolderRules.IsValidArguments(item.Arguments))
                    return "arguments";

                if (!StartupFolderRules.ArgumentsReferenceOnlyTrustedPaths(item.Arguments, system.IsTrustedTarget))
                    return "arguments-not-trusted";

                if (system.ResolveFile(item.Name) is null)
                    return "no-such-entry";

                return system.IsTrustedTarget(item.Target!) ? null : "target-not-trusted";
            case StartupFolderRequest.Rename:
                if (item.Target is not null || item.Arguments is not null)
                    return "fields";

                if (!StartupFolderRules.IsValidRename(item.Name, item.NewName)
                    || string.Equals(item.Name, item.NewName, StringComparison.OrdinalIgnoreCase))
                {
                    return "new-name";
                }

                if (system.ResolveFile(item.Name) is null)
                    return "no-such-entry";

                return system.NameTaken(item.NewName!) ? "name-taken" : null;
            case StartupFolderRequest.Delete:
                if (item.NewName is not null || item.Target is not null || item.Arguments is not null)
                    return "fields";

                return system.ResolveFile(item.Name) is null ? "no-such-entry" : null;
            default:
                return "unknown-action";
        }
    }

    private static bool IsSidSpelling(string sid) =>
        sid.Length is > 4 and <= 184 && sid.StartsWith("S-1-", StringComparison.Ordinal)
        && sid.All(c => c is '-' || char.IsAsciiDigit(c) || c == 'S');

    public static async Task RunJobAsync(
        JsonElement payload, StreamWriter writer, string jobId, LoggingService logging, CancellationToken cancellationToken)
    {
        var system = SystemForTest.Value ?? new StartupFolderSystem(logging);
        var (item, refusal) = Parse(payload);
        if (item is null)
        {
            logging.Warn($"Startup folder change refused: {refusal}.");
            StartupWorker.SendResult(writer, jobId, 0, success: false, detail: refusal);
            ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
            return;
        }

        if (Validate(item, system) is { } reason)
        {
            logging.Warn($"Startup folder change refused: {reason}.");
            StartupWorker.SendResult(writer, jobId, 0, success: false, detail: reason);
            ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
            return;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var detail = await Task.Run(() => Apply(item, system, logging), cancellationToken);
            StartupWorker.SendResult(writer, jobId, 0, success: true, detail: detail);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException
                                      or UnauthorizedAccessException or IOException or System.Security.SecurityException
                                      or ArgumentException or InvalidOperationException)
        {
            logging.Warn($"Startup folder change {item.Action} failed: {ex.GetType().Name}.");
            StartupWorker.SendResult(writer, jobId, 0, success: false, detail: ex.Message);
        }

        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
    }

    /// <summary>
    /// Applies one validated item and returns the Detail for the result (null normally; the other account's name when a
    /// recycle landed in that account's bin). The file is looked up again here: the path of the check is never reused.
    /// </summary>
    internal static string? Apply(StartupFolderRequest item, IStartupFolderSystem system, LoggingService logging)
    {
        var path = system.ResolveFile(item.Name) ?? throw new IOException("no-such-entry");
        switch (item.Action)
        {
            case StartupFolderRequest.Edit:
                system.EditLink(path, item.Target!, item.Arguments ?? string.Empty);
                logging.Info("Startup folder: a shortcut of the common startup folder was edited.");
                return null;
            case StartupFolderRequest.Rename:
                system.Rename(path, item.NewName!);
                logging.Info("Startup folder: an entry of the common startup folder was renamed.");
                return null;
            case StartupFolderRequest.Delete:
                if (!system.Recycle(path))
                    throw new IOException("recycle-failed");

                var account = system.CurrentAccount;
                var other = item.CallerSid is not null
                    && !string.Equals(item.CallerSid, account.Sid, StringComparison.OrdinalIgnoreCase);
                logging.Info(other
                    ? $"Startup folder: an entry of the common startup folder went to the recycle bin of the administrator account {account.Name}."
                    : "Startup folder: an entry of the common startup folder went to the recycle bin.");
                return other ? OtherAccountPrefix + account.Name : null;
            default:
                throw new InvalidOperationException("unknown action");
        }
    }
}
