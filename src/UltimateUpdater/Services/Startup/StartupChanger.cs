using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Platform;
using static UltimateUpdater.Services.Startup.StartupReadHelpers;

namespace UltimateUpdater.Services.Startup;

public enum StartupChangeOutcome
{
    Done,

    /// <summary>The change touches the whole PC (or a task the account may not edit): the admin helper has to do it.</summary>
    NeedsElevation,

    /// <summary>The entry is not one this change is allowed for; nothing was touched.</summary>
    Refused,

    /// <summary>The change was tried and failed; the reason is in the log.</summary>
    Failed,

    /// <summary>Windows owns this switch (Store apps): the Settings page was opened instead.</summary>
    OpenedSettings,
}

/// <summary>Everything StartupChanger reaches outside its own logic, so a test can swap each for a fake or a temp location.</summary>
internal sealed record StartupChangerOptions
{
    /// <summary>The sub path of HKCU all registry work goes below. Empty for the real hive; a test uses its own subkey.</summary>
    public string UserRootPath { get; init; } = string.Empty;

    public string UserStartupFolder { get; init; } =
        Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify);

    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>Exports the given key roots (shorthand text such as <c>HKCU\Software\...</c>) to an undo file; null = nothing was saved.</summary>
    public Func<IReadOnlyList<string>, CancellationToken, Task<RegistryBackupService.RegistryBackupResult?>>? Backup { get; init; }

    /// <summary>The same for keys saved with their own values only (a service key; its subkeys are not readable unelevated).</summary>
    public Func<IReadOnlyList<string>, CancellationToken, Task<RegistryBackupService.RegistryBackupResult?>>? BackupValues { get; init; }

    /// <summary>Moves a file to the recycle bin; true when it moved.</summary>
    public Func<string, bool>? Recycle { get; init; }

    /// <summary>Starts a program or file with an optional argument line.</summary>
    public Action<string, string?>? Launch { get; init; }

    public Action<string>? OpenFolder { get; init; }

    public Action<string>? OpenUri { get; init; }

    public IStartupTaskControl? Tasks { get; init; }

    /// <summary>The admin helper; null = machine-scope changes cannot be sent (a copy without a session).</summary>
    public IStartupAdminHost? Admin { get; init; }
}

/// <summary>
/// Changes startup entries of the signed-in account without admin rights: switch on or off through
/// StartupApproved (the way Task Manager does, reversible), start, pause and run the account's own tasks,
/// remove a broken entry with an undo copy. Anything that needs admin rights (machine scope, services, a task the
/// account may not edit) returns <see cref="StartupChangeOutcome.NeedsElevation"/> and nothing is touched here.
/// </summary>
internal sealed partial class StartupChanger
{
    private const string OwnTaskPrefix = "UltimateUpdater ";
    private const string MicrosoftTasks = @"\Microsoft\";
    internal const string StartupAppsSettingsUri = "ms-settings:startupapps";

    private readonly LoggingService _logging;
    private readonly StartupChangerOptions _options;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<RegistryBackupService.RegistryBackupResult?>> _backup;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<RegistryBackupService.RegistryBackupResult?>> _backupValues;
    private readonly Func<string, bool> _recycle;
    private readonly Action<string, string?> _launch;
    private readonly Action<string> _openFolder;
    private readonly Action<string> _openUri;
    private readonly IStartupTaskControl _tasks;
    private readonly IStartupAdminHost? _admin;

    public StartupChanger(LoggingService logging, RegistryCleanupSettings? registryBackup = null,
        Elevation.ElevatedHost? elevated = null)
        : this(logging, new StartupChangerOptions { Admin = elevated is null ? null : new ElevatedStartupAdminHost(elevated) },
            registryBackup)
    {
    }

    internal StartupChanger(LoggingService logging, StartupChangerOptions options, RegistryCleanupSettings? registryBackup = null)
    {
        _logging = logging;
        _options = options;
        var folder = registryBackup?.BackupFolder ?? RegistryCleanupSettings.DefaultBackupFolder;
        var retention = registryBackup?.RetentionCount ?? 5;
        _backup = options.Backup ?? ((roots, token) =>
            RegistryBackupService.BackupRootsBeforeWriteAsync(
                roots, folder, retention, logging, token, filePrefix: RegistryBackupService.ChangeFilePrefix));
        _backupValues = options.BackupValues ?? ((roots, token) =>
            RegistryBackupService.BackupRootsBeforeWriteAsync(
                roots, folder, retention, logging, token, valuesOnly: true, filePrefix: RegistryBackupService.ChangeFilePrefix));
        _recycle = options.Recycle ?? (path => RecycleBinDeleter.DeleteToRecycleBin(path, logging));
        _launch = options.Launch ?? ((target, arguments) => UriLauncher.LaunchDetached(target, logging, arguments: arguments));
        _openFolder = options.OpenFolder ?? (path => UriLauncher.LaunchFolderDetached(path, logging));
        _openUri = options.OpenUri ?? (uri => UriLauncher.LaunchDetached(uri, logging));
        _tasks = options.Tasks ?? new StartupTaskControl();
        _admin = options.Admin;
    }

    /// <summary>
    /// Switches an entry on or off. Run values and startup-folder files of the own account go through the HKCU
    /// StartupApproved key; Store apps open Windows' own page (its State value is Windows' to write); the account's
    /// own tasks use the Task Scheduler. Everything else is for the admin helper.
    /// </summary>
    public StartupChangeOutcome SetEnabled(StartupEntry entry, bool enabled)
    {
        switch (entry.Kind)
        {
            case StartupKind.Service:
                return StartupChangeOutcome.NeedsElevation;
            case StartupKind.Task:
                return ChangeTask(entry, task => _tasks.SetEnabled(task, enabled), "switch");
        }

        if (entry.Location == StartupLocation.StoreApp)
        {
            if (entry.Locked)
                return StartupChangeOutcome.Refused;

            _openUri(StartupAppsSettingsUri);
            return StartupChangeOutcome.OpenedSettings;
        }

        if (entry.Scope != StartupScope.User)
            return StartupChangeOutcome.NeedsElevation;

        var approvalKey = ApprovalKeyOf(entry.Location);
        if (approvalKey is null || !IsValidValueName(entry.Name))
            return StartupChangeOutcome.Refused;

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(UserPath(StartupAppReader.ApprovedRoot + @"\" + approvalKey), writable: true);
            key.SetValue(entry.Name, StartupApprovedCodec.Encode(enabled, _options.UtcNow()), RegistryValueKind.Binary);
            _logging.Info($"Startup: {(enabled ? "enabled" : "disabled")} an entry of {entry.Location}.");
            return StartupChangeOutcome.Done;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or ArgumentException)
        {
            _logging.Warn($"Startup: could not write the approval of an entry of {entry.Location}: {ex.GetType().Name}.");
            return StartupChangeOutcome.Failed;
        }
    }

    /// <summary>
    /// Removes an entry of the own account whose program is gone. A Run value is saved to an undo file first and
    /// only then deleted; a startup-folder file goes to the recycle bin, never a hard delete. A present target, a
    /// machine entry or a missing undo copy refuses the removal.
    /// </summary>
    public async Task<StartupChangeOutcome> RemoveBrokenAsync(StartupEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.Kind != StartupKind.App || !entry.TargetMissing || string.IsNullOrEmpty(entry.ExecutablePath))
            return StartupChangeOutcome.Refused;

        if (entry.Scope != StartupScope.User)
            return StartupChangeOutcome.NeedsElevation;

        // The program must still be gone right now: the entry may be minutes old and the app reinstalled meanwhile.
        if (Probe(entry.ExecutablePath) is not (TargetState.Missing or TargetState.Directory))
            return StartupChangeOutcome.Refused;

        switch (entry.Location)
        {
            case StartupLocation.RunUser or StartupLocation.RunOnceUser:
                return await RemoveRunValueAsync(entry, cancellationToken);
            case StartupLocation.StartupFolderUser:
                return RemoveFolderFile(entry);
            default:
                return StartupChangeOutcome.Refused;
        }
    }

    private async Task<StartupChangeOutcome> RemoveRunValueAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        var runKey = StartupAppReader.CurrentVersion + (entry.Location == StartupLocation.RunUser ? @"\Run" : @"\RunOnce");
        if (!IsValidValueName(entry.Name))
            return StartupChangeOutcome.Refused;

        try
        {
            using (var probe = Registry.CurrentUser.OpenSubKey(UserPath(runKey), writable: false))
            {
                if (probe?.GetValue(entry.Name) is null)
                    return StartupChangeOutcome.Refused;
            }

            // The undo copy comes first and decides: no copy, no delete.
            var backup = await _backup([@"HKCU\" + UserPath(runKey)], cancellationToken);
            if (backup is null)
            {
                _logging.Warn("Startup: the undo copy of the Run key could not be written; the entry was kept.");
                return StartupChangeOutcome.Failed;
            }

            using var key = Registry.CurrentUser.OpenSubKey(UserPath(runKey), writable: true);
            if (key is null)
                return StartupChangeOutcome.Failed;

            key.DeleteValue(entry.Name, throwOnMissingValue: false);
            _logging.Info("Startup: removed a broken Run entry; the undo copy was saved.");
            return StartupChangeOutcome.Done;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or ArgumentException)
        {
            _logging.Warn($"Startup: could not remove a broken Run entry: {ex.GetType().Name}.");
            return StartupChangeOutcome.Failed;
        }
    }

    private StartupChangeOutcome RemoveFolderFile(StartupEntry entry)
    {
        var path = FolderFileOf(entry);
        if (path is null || !File.Exists(path))
            return StartupChangeOutcome.Refused;

        if (_recycle(path))
        {
            _logging.Info("Startup: moved a broken startup folder entry to the recycle bin.");
            return StartupChangeOutcome.Done;
        }

        _logging.Warn("Startup: a broken startup folder entry could not be moved to the recycle bin.");
        return StartupChangeOutcome.Failed;
    }

    /// <summary>Opens the folder that holds the entry's program (or its shortcut), nothing else.</summary>
    public bool OpenLocation(StartupEntry entry)
    {
        var folder = entry.Location is StartupLocation.StartupFolderUser or StartupLocation.StartupFolderCommon
            ? FolderFileOf(entry) is { } file ? Path.GetDirectoryName(file) : null
            : entry.ExecutablePath is { } exe && Path.IsPathFullyQualified(exe) ? Path.GetDirectoryName(exe) : null;
        if (string.IsNullOrEmpty(folder))
            return false;

        _openFolder(folder);
        return true;
    }

    /// <summary>
    /// Starts an app entry now, unelevated: its program with the arguments of its command, or the startup-folder file
    /// itself. Never through a command interpreter. A task entry runs through the Task Scheduler.
    /// </summary>
    public StartupChangeOutcome Start(StartupEntry entry)
    {
        if (entry.Kind == StartupKind.Task)
            return ChangeTask(entry, _tasks.Run, "start");

        if (entry.Kind != StartupKind.App || entry.Location == StartupLocation.StoreApp || entry.TargetMissing)
            return StartupChangeOutcome.Refused;

        if (entry.Location is StartupLocation.StartupFolderUser or StartupLocation.StartupFolderCommon)
        {
            var file = FolderFileOf(entry);
            if (file is null)
                return StartupChangeOutcome.Refused;

            _launch(file, null);
            return StartupChangeOutcome.Done;
        }

        if (entry.ExecutablePath is not { } exe || !Path.IsPathFullyQualified(exe) || entry.Command is null
            || !TryArguments(entry.Command, exe, out var arguments))
        {
            return StartupChangeOutcome.Refused;
        }

        _launch(exe, arguments);
        return StartupChangeOutcome.Done;
    }

    /// <summary>Opens Windows' own startup apps page, where the switch of a Store app lives.</summary>
    public void OpenWindowsSettings() => _openUri(StartupAppsSettingsUri);

    /// <summary>Opens a web search for the entry's name and publisher in the default browser.</summary>
    public bool SearchWeb(StartupEntry entry)
    {
        var terms = string.Join(' ', new[] { entry.DisplayName, entry.Publisher }.Where(t => !string.IsNullOrWhiteSpace(t)));
        if (terms.Length == 0)
            return false;

        _openUri("https://www.google.com/search?q=" + Uri.EscapeDataString(terms));
        return true;
    }

    private StartupChangeOutcome ChangeTask(StartupEntry entry, Action<string> change, string what)
    {
        var path = entry.TaskPath;
        if (!StartupTaskControl.IsValidTaskPath(path))
            return StartupChangeOutcome.Refused;

        // The app's own tasks are managed by the app's own settings, never from this list.
        if (entry.IsOwn || path[(path.LastIndexOf('\\') + 1)..].StartsWith(OwnTaskPrefix, StringComparison.OrdinalIgnoreCase))
            return StartupChangeOutcome.Refused;

        if (path.StartsWith(MicrosoftTasks, StringComparison.OrdinalIgnoreCase) || entry.Locked)
            return StartupChangeOutcome.NeedsElevation;

        try
        {
            change(path);
            _logging.Info($"Startup: task {what} done.");
            return StartupChangeOutcome.Done;
        }
        catch (COMException ex) when (ex.HResult == StartupTaskControl.AccessDenied)
        {
            return StartupChangeOutcome.NeedsElevation;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or UnauthorizedAccessException)
        {
            _logging.Warn($"Startup: task {what} failed: {ex.GetType().Name}.");
            return StartupChangeOutcome.Failed;
        }
    }

    /// <summary>The key below the Explorer approval root that holds an entry location's switch.</summary>
    internal static string? ApprovalKeyOf(StartupLocation location) => location switch
    {
        StartupLocation.RunUser or StartupLocation.RunOnceUser => "Run",
        StartupLocation.StartupFolderUser => "StartupFolder",
        _ => null,
    };

    private string UserPath(string relative) =>
        _options.UserRootPath.Length == 0 ? relative : _options.UserRootPath.TrimEnd('\\') + @"\" + relative;

    private string? FolderFileOf(StartupEntry entry)
    {
        if (!IsPlainFileName(entry.Name))
            return null;

        var folder = entry.Location == StartupLocation.StartupFolderCommon
            ? Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup, Environment.SpecialFolderOption.DoNotVerify)
            : _options.UserStartupFolder;
        return string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, entry.Name);
    }

    internal static bool IsPlainFileName(string name) =>
        name.Length is > 0 and <= 255 && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !name.EndsWith(' ') && !name.EndsWith('.');

    private static bool IsValidValueName(string name) =>
        name.Length <= MaxValueLength && !name.Any(char.IsControl);

    /// <summary>
    /// The argument text of a Run command after its program. The command must start with the program (quoted or
    /// not); a command that does not is refused rather than guessed at.
    /// </summary>
    internal static bool TryArguments(string command, string executable, out string? arguments)
    {
        arguments = null;
        var text = command.Trim();
        string rest;
        if (text.StartsWith('"'))
        {
            var close = text.IndexOf('"', 1);
            if (close < 0 || !string.Equals(text[1..close], executable, StringComparison.OrdinalIgnoreCase))
                return false;

            rest = text[(close + 1)..];
        }
        else
        {
            if (!text.StartsWith(executable, StringComparison.OrdinalIgnoreCase))
                return false;

            rest = text[executable.Length..];
            if (rest.Length > 0 && !char.IsWhiteSpace(rest[0]))
                return false;
        }

        rest = rest.Trim();
        arguments = rest.Length == 0 ? null : rest;
        return true;
    }
}
