using System.IO;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Services.Startup;

public enum StartupFolderOutcome
{
    Done,

    /// <summary>The request was not allowed (a name or target that fails the rules, a file that is gone, a link); nothing changed.</summary>
    Refused,

    /// <summary>The user turned the administrator prompt down.</summary>
    Declined,

    /// <summary>It was tried and did not work; the entry is unchanged.</summary>
    Failed,

    /// <summary>The common folder needs the admin helper and this copy has none.</summary>
    NeedsElevation,
}

/// <summary>The old command of an edited shortcut, kept for the session so the window can offer to put it back.</summary>
internal sealed record StartupFolderEditUndo(StartupLocation Location, string Name, string Target, string Arguments);

/// <summary>What one startup folder change did.</summary>
/// <param name="Name">The file name of the entry after the change (the new name for an add or a rename).</param>
/// <param name="MessageKey">The resx key of the message to show; null when nothing needs saying.</param>
/// <param name="Account">The administrator account that holds the recycled file, when it is not the signed-in one.</param>
internal sealed record StartupFolderResult(
    StartupFolderOutcome Outcome, string? Name = null, string? MessageKey = null, string? Account = null,
    StartupFolderEditUndo? Undo = null);

/// <summary>Everything the editor reaches outside its own logic, so a test can swap each for a fake or a temp location.</summary>
internal sealed record StartupFolderEditorOptions
{
    public string UserFolder { get; init; } =
        Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>The all-users startup folder, read (never written) here to keep the old command of an edited shortcut; null when the shell names none.</summary>
    public string? CommonFolder { get; init; } = KnownFolderPaths.CommonStartup();

    /// <summary>The sub path of HKCU the StartupApproved key lives below. Empty for the real hive; a test uses its own subkey.</summary>
    public string UserRootPath { get; init; } = string.Empty;

    /// <summary>Moves a file to the recycle bin; true when it moved.</summary>
    public Func<string, bool>? Recycle { get; init; }

    /// <summary>Exports key roots (shorthand text such as <c>HKCU\Software\...</c>) to an undo file; null = nothing was saved.</summary>
    public Func<IReadOnlyList<string>, CancellationToken, Task<RegistryBackupService.RegistryBackupResult?>>? Backup { get; init; }

    public IStartupAdminHost? Admin { get; init; }

    /// <summary>The SID of the signed-in account, sent with a common folder change to tell whose recycle bin took the file.</summary>
    public string? UserSid { get; init; }
}

/// <summary>
/// Adds, edits, renames and deletes entries of the startup folders. The folder of the signed-in account is changed
/// here without admin rights; the common folder (all users) only through the admin helper's "autostart-folder" job,
/// which re-checks everything. A delete is always a move to the recycle bin and keeps the entry's switch, so a restore
/// brings the state back too. Nothing here starts a program.
/// </summary>
internal sealed class StartupFolderEditor
{
    internal const string RecycledOtherAccountKey = "StartupFolderRecycledOtherAccount";
    private const int MaxClashNumber = 99;
    private static readonly JsonSerializerOptions WorkerJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly LoggingService _logging;
    private readonly StartupFolderEditorOptions _options;
    private readonly Func<string, bool> _recycle;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<RegistryBackupService.RegistryBackupResult?>> _backup;

    public StartupFolderEditor(LoggingService logging, RegistryCleanupSettings? registryBackup = null, ElevatedHost? elevated = null)
        : this(logging, new StartupFolderEditorOptions { Admin = elevated is null ? null : new ElevatedStartupAdminHost(elevated) },
            registryBackup)
    {
    }

    internal StartupFolderEditor(LoggingService logging, StartupFolderEditorOptions options, RegistryCleanupSettings? registryBackup = null)
    {
        _logging = logging;
        _options = options;
        var folder = registryBackup?.BackupFolder ?? RegistryCleanupSettings.DefaultBackupFolder;
        var retention = registryBackup?.RetentionCount ?? 5;
        _backup = options.Backup ?? ((roots, token) =>
            RegistryBackupService.BackupRootsBeforeWriteAsync(
                roots, folder, retention, logging, token, filePrefix: RegistryBackupService.ChangeFilePrefix));
        _recycle = options.Recycle ?? (path => RecycleBinDeleter.DeleteToRecycleBin(path, logging));
    }

    /// <summary>
    /// Creates <c>&lt;name&gt;.lnk</c> in the startup folder of the signed-in account. The name must pass the name rules
    /// (a clash gets " (2)", " (3)"); the target must be an existing file of a local drive.
    /// </summary>
    public StartupFolderResult AddShortcut(string target, string? arguments, string name)
    {
        if (!StartupFolderRules.IsValidBaseName(name) || !IsUsableTarget(target) || !StartupFolderRules.IsValidArguments(arguments))
            return new StartupFolderResult(StartupFolderOutcome.Refused);

        try
        {
            Directory.CreateDirectory(_options.UserFolder);
            string? fileName = null;
            for (var number = 1; number <= MaxClashNumber && fileName is null; number++)
            {
                var candidate = (number == 1 ? name : $"{name} ({number})") + ".lnk";
                if (!File.Exists(Path.Combine(_options.UserFolder, candidate)) && !Directory.Exists(Path.Combine(_options.UserFolder, candidate)))
                    fileName = candidate;
            }

            if (fileName is null || !StartupFolderRules.IsPlainName(fileName))
                return new StartupFolderResult(StartupFolderOutcome.Refused);

            StartMenuShortcuts.WriteLink(Path.Combine(_options.UserFolder, fileName), target, arguments, keepExisting: false);
            _logging.Info("Startup folder: added a shortcut to the startup folder.");
            return new StartupFolderResult(StartupFolderOutcome.Done, fileName);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            _logging.Warn($"Startup folder: could not add a shortcut: {ex.GetType().Name}.");
            return new StartupFolderResult(StartupFolderOutcome.Failed);
        }
    }

    /// <summary>Changes the target and arguments of a shortcut entry (.lnk only). The old command comes back in the result for an undo.</summary>
    public async Task<StartupFolderResult> EditShortcutAsync(
        StartupEntry entry, string target, string? arguments, CancellationToken cancellationToken = default)
    {
        if (!IsFolderEntry(entry, out var common) || !string.Equals(StartupFolderRules.ExtensionOf(entry.Name), ".lnk", StringComparison.OrdinalIgnoreCase)
            || !IsUsableTarget(target) || !StartupFolderRules.IsValidArguments(arguments))
        {
            return new StartupFolderResult(StartupFolderOutcome.Refused);
        }

        // The helper refuses these too; checking here keeps a request that cannot pass from raising the prompt.
        if (common && (GenericHostPrograms.IsGenericHost(target)
            || !StartupFolderRules.ArgumentsReferenceOnlyTrustedPaths(arguments, new StartupFolderSystem(_logging).IsTrustedTarget)))
        {
            return new StartupFolderResult(StartupFolderOutcome.Refused);
        }

        if (common)
        {
            // The old command is read before anything is sent (the common folder is readable without admin rights): the
            // helper overwrites the shortcut in place, so this is the only copy an undo can come from.
            var oldCommon = ReadCommonCommand(entry.Name);
            var done = await RunAdminAsync(new StartupFolderRequest
            {
                Action = StartupFolderRequest.Edit, Name = entry.Name, Target = target, Arguments = arguments ?? string.Empty,
                CallerSid = CallerSid(),
            }, entry.Name, backupApprovedKey: false, cancellationToken);

            return done.Outcome == StartupFolderOutcome.Done && oldCommon is { } was
                ? done with { Undo = new StartupFolderEditUndo(entry.Location, entry.Name, was.Target, was.Arguments) }
                : done;
        }

        try
        {
            if (UserFile(entry.Name) is not { } path)
                return new StartupFolderResult(StartupFolderOutcome.Refused);

            var old = StartMenuShortcuts.ReadCommand(path);
            StartMenuShortcuts.WriteLink(path, target, arguments, keepExisting: true);
            _logging.Info("Startup folder: edited a shortcut of the startup folder.");
            return new StartupFolderResult(StartupFolderOutcome.Done, entry.Name,
                Undo: old is { } was ? new StartupFolderEditUndo(entry.Location, entry.Name, was.Target, was.Arguments) : null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            _logging.Warn($"Startup folder: could not edit a shortcut: {ex.GetType().Name}.");
            return new StartupFolderResult(StartupFolderOutcome.Failed);
        }
    }

    /// <summary>Renames an entry in its own folder. The extension stays; the switch of the entry moves with the file.</summary>
    public async Task<StartupFolderResult> RenameAsync(
        StartupEntry entry, string newName, CancellationToken cancellationToken = default)
    {
        if (!IsFolderEntry(entry, out var common) || !StartupFolderRules.IsValidRename(entry.Name, newName)
            || string.Equals(entry.Name, newName, StringComparison.OrdinalIgnoreCase))
        {
            return new StartupFolderResult(StartupFolderOutcome.Refused);
        }

        if (common)
        {
            return await RunAdminAsync(new StartupFolderRequest
            {
                Action = StartupFolderRequest.Rename, Name = entry.Name, NewName = newName, CallerSid = CallerSid(),
            }, newName, backupApprovedKey: true, cancellationToken);
        }

        try
        {
            if (UserFile(entry.Name) is not { } path || File.Exists(Path.Combine(_options.UserFolder, newName))
                || Directory.Exists(Path.Combine(_options.UserFolder, newName)))
            {
                return new StartupFolderResult(StartupFolderOutcome.Refused);
            }

            var approvedPath = UserApprovedPath();
            byte[]? state;
            using (var read = Registry.CurrentUser.OpenSubKey(approvedPath, writable: false))
                state = read?.GetValue(entry.Name) as byte[];

            // A value that moves is saved first; no undo copy, no rename.
            if (state is not null && await _backup([@"HKCU\" + approvedPath], cancellationToken) is null)
            {
                _logging.Warn("Startup folder: the undo copy of the startup switches could not be written; the entry was kept.");
                return new StartupFolderResult(StartupFolderOutcome.Failed);
            }

            File.Move(path, Path.Combine(_options.UserFolder, newName), overwrite: false);
            if (state is not null)
            {
                try
                {
                    using var key = Registry.CurrentUser.CreateSubKey(approvedPath, writable: true);
                    key.SetValue(newName, state, RegistryValueKind.Binary);
                    key.DeleteValue(entry.Name, throwOnMissingValue: false);
                }
                catch (Exception ex) when (IsExpected(ex))
                {
                    // A half-done rename would show a switched-off entry as on.
                    File.Move(Path.Combine(_options.UserFolder, newName), path, overwrite: false);
                    throw;
                }
            }

            _logging.Info("Startup folder: renamed an entry of the startup folder.");
            return new StartupFolderResult(StartupFolderOutcome.Done, newName);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            _logging.Warn($"Startup folder: could not rename an entry: {ex.GetType().Name}.");
            return new StartupFolderResult(StartupFolderOutcome.Failed);
        }
    }

    /// <summary>Moves an entry to the recycle bin, never deletes it for good. The entry's switch stays, so a restore restores the state.</summary>
    public async Task<StartupFolderResult> DeleteAsync(StartupEntry entry, CancellationToken cancellationToken = default)
    {
        if (!IsFolderEntry(entry, out var common))
            return new StartupFolderResult(StartupFolderOutcome.Refused);

        if (common)
        {
            return await RunAdminAsync(new StartupFolderRequest
            {
                Action = StartupFolderRequest.Delete, Name = entry.Name, CallerSid = CallerSid(),
            }, entry.Name, backupApprovedKey: false, cancellationToken);
        }

        if (UserFile(entry.Name) is not { } path)
            return new StartupFolderResult(StartupFolderOutcome.Refused);

        if (!_recycle(path))
        {
            _logging.Warn("Startup folder: an entry could not be moved to the recycle bin.");
            return new StartupFolderResult(StartupFolderOutcome.Failed);
        }

        _logging.Info("Startup folder: moved an entry of the startup folder to the recycle bin.");
        return new StartupFolderResult(StartupFolderOutcome.Done, entry.Name);
    }

    private async Task<StartupFolderResult> RunAdminAsync(
        StartupFolderRequest request, string resultName, bool backupApprovedKey, CancellationToken cancellationToken)
    {
        if (_options.Admin is not { } admin)
            return new StartupFolderResult(StartupFolderOutcome.NeedsElevation);

        // The rename rewrites the entry's switch in the machine hive; that key is saved first and decides.
        if (backupApprovedKey && MachineApprovedKeyExists())
        {
            var root = @"HKLM\" + StartupAppReader.ApprovedRoot + @"\StartupFolder";
            var backup = await _backup([root], cancellationToken);
            if (backup is null || !backup.ExportedRoots.Contains(root, StringComparer.OrdinalIgnoreCase))
            {
                _logging.Warn("Startup folder: the undo copy of the startup switches could not be written; nothing was sent.");
                return new StartupFolderResult(StartupFolderOutcome.Failed, MessageKey: StartupWorker.FailedKey);
            }
        }

        InstallProgressMessage? answer = null;
        var summary = new ElevationSummary(0, 0, 0, 1);
        var ran = await admin.RunAsync(StartupFolderWorker.JobKind, new[] { request }, line =>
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

            if (message is { Type: "result", SourceId: StartupWorker.SourceId, ItemId: "0" })
                answer = message;

            return message?.Type != "done";
        }, exclusive: true, summary, cancellationToken);

        if (!ran)
        {
            return admin.WasDeclined
                ? new StartupFolderResult(StartupFolderOutcome.Declined, MessageKey: "AutostartNeedsAdminCancelled")
                : new StartupFolderResult(StartupFolderOutcome.Failed, MessageKey: StartupWorker.FailedKey);
        }

        if (answer is not { Success: true })
        {
            _logging.Warn("Startup folder: the admin helper did not apply the change.");
            return new StartupFolderResult(StartupFolderOutcome.Failed, MessageKey: StartupWorker.FailedKey);
        }

        if (answer.Detail is { } detail && detail.StartsWith(StartupFolderWorker.OtherAccountPrefix, StringComparison.Ordinal))
        {
            return new StartupFolderResult(StartupFolderOutcome.Done, resultName, RecycledOtherAccountKey,
                detail[StartupFolderWorker.OtherAccountPrefix.Length..]);
        }

        return new StartupFolderResult(StartupFolderOutcome.Done, resultName);
    }

    /// <summary>The stored target and arguments of a shortcut entry of either startup folder (to prefill the edit dialog), or null when it cannot be read.</summary>
    public (string Target, string Arguments)? ReadShortcut(StartupEntry entry)
    {
        if (!IsFolderEntry(entry, out var common)
            || !string.Equals(StartupFolderRules.ExtensionOf(entry.Name), ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (common)
            return ReadCommonCommand(entry.Name);

        try
        {
            return UserFile(entry.Name) is { } path ? StartMenuShortcuts.ReadCommand(path) : null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null;
        }
    }

    /// <summary>The stored target and arguments of a shortcut of the common folder, or null when it cannot be read.</summary>
    private (string Target, string Arguments)? ReadCommonCommand(string name)
    {
        try
        {
            if (_options.CommonFolder is not { Length: > 0 } folder || !StartupFolderRules.IsPlainName(name))
                return null;

            var path = Path.Combine(folder, name);
            return File.Exists(path) ? StartMenuShortcuts.ReadCommand(path) : null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null;
        }
    }

    private static bool MachineApprovedKeyExists()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(StartupAppReader.ApprovedRoot + @"\StartupFolder", writable: false);
        return key is not null;
    }

    private string CallerSid()
    {
        if (_options.UserSid is { } sid)
            return sid;

        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? string.Empty;
    }

    private string UserApprovedPath() =>
        (_options.UserRootPath.Length == 0 ? string.Empty : _options.UserRootPath.TrimEnd('\\') + @"\")
        + StartupAppReader.ApprovedRoot + @"\StartupFolder";

    /// <summary>The entry must be a file entry of one of the two startup folders with a plain name of a handled type.</summary>
    private static bool IsFolderEntry(StartupEntry entry, out bool common)
    {
        common = entry.Location == StartupLocation.StartupFolderCommon;
        return entry.Location is StartupLocation.StartupFolderUser or StartupLocation.StartupFolderCommon
            && StartupFolderRules.IsPlainName(entry.Name) && StartupFolderRules.ExtensionOf(entry.Name) is not null;
    }

    /// <summary>The path of an existing, non-link file of the own startup folder, or null.</summary>
    private string? UserFile(string name)
    {
        var path = Path.Combine(_options.UserFolder, name);
        return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 ? path : null;
    }

    /// <summary>A target that is spelled as an absolute local path and is an existing file.</summary>
    private static bool IsUsableTarget(string? target) =>
        StartupFolderRules.IsValidTargetSpelling(target) && File.Exists(target);

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException
            or System.Runtime.InteropServices.COMException or NotSupportedException;
}
