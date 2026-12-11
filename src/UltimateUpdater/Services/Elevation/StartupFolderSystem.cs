using System.IO;
using System.Security.Principal;
using Microsoft.Win32;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// The real common startup folder behind <see cref="StartupFolderWorker"/>. The folder comes from the shell, never from
/// the pipe; a file is only ever a direct child of it; a link on the file or on any folder above it refuses the work.
/// The folder is writable by administrators only, so nothing in it can be swapped between a check and the change by
/// anyone this job does not already trust.
/// </summary>
internal sealed class StartupFolderSystem(LoggingService logging, string? folderForTest = null) : IStartupFolderSystem
{
    public (string Sid, string Name) CurrentAccount
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return (identity.User?.Value ?? string.Empty, identity.Name);
        }
    }

    public string? ResolveFile(string name)
    {
        if (!StartupFolderRules.IsPlainName(name) || FolderPath() is not { } folder)
            return null;

        var path = Path.Combine(folder, name);
        try
        {
            // The file must be listed under exactly this name. A short (8.3) alias opens the same file but is not its
            // name: a rename keyed by the alias would miss the entry's StartupApproved value and leave it orphaned.
            if (!Directory.EnumerateFiles(folder).Any(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase)))
                return null;

            // A direct child: the folder part of the combined path is the folder itself and nothing else.
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), folder, StringComparison.OrdinalIgnoreCase))
                return null;

            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
                || CleanupSafety.AncestryLeadsThroughLink(path))
            {
                return null;
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public bool NameTaken(string name)
    {
        if (!StartupFolderRules.IsPlainName(name) || FolderPath() is not { } folder)
            return true;

        try
        {
            return File.Exists(Path.Combine(folder, name)) || Directory.Exists(Path.Combine(folder, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true;
        }
    }

    public bool IsTrustedTarget(string target)
    {
        if (!CleanupSafety.IsLocalPathWithoutLinks(target) || !File.Exists(target))
            return false;

        try
        {
            // The pin keeps the file and its folders from being renamed or replaced while the verdict is read.
            using var pin = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ElevatedPathTrust.IsTrustedLocation(target, pin)
                && RegistryBackupService.TryGetFinalPath(pin.SafeFileHandle) is { } final && IsFinalNameAcceptable(final, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// The name the system really reaches the pinned file under must be the spelled target, and must not be a generic
    /// host: a short (8.3) alias or a stream spelling can pass the spelled-name list while the final name is a shell.
    /// </summary>
    internal static bool IsFinalNameAcceptable(string finalPath, string target)
    {
        try
        {
            return string.Equals(finalPath, Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)
                && !GenericHostPrograms.IsGenericHost(finalPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public void EditLink(string path, string target, string arguments) =>
        StartMenuShortcuts.WriteLink(path, target, arguments, keepExisting: true, dropRunAs: true);

    public void Rename(string path, string newName)
    {
        var folder = Path.GetDirectoryName(path) ?? throw new IOException("no-folder");
        var oldName = Path.GetFileName(path);
        var destination = Path.Combine(folder, newName);

        // The switch of the entry moves with it, so a disabled entry stays disabled. A name that exists is never replaced.
        byte[]? state = null;
        using (var read = OpenApproved(writable: false))
            state = read?.GetValue(oldName) as byte[];

        File.Move(path, destination, overwrite: false);
        if (state is null)
            return;

        try
        {
            using var key = OpenApproved(writable: true) ?? throw new IOException("approval-key");
            key.SetValue(newName, state, RegistryValueKind.Binary);
            key.DeleteValue(oldName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            // Put the file back: a half-done rename would show the entry as enabled when it was off.
            File.Move(destination, path, overwrite: false);
            logging.Warn("Startup folder: the switch of a renamed entry could not be moved; the rename was undone.");
            throw;
        }
    }

    public bool Recycle(string path) => RecycleBinDeleter.DeleteToRecycleBin(path, logging);

    private string? FolderPath() => (folderForTest ?? KnownFolderPaths.CommonStartup()) is { } folder
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))
        : null;

    private static RegistryKey? OpenApproved(bool writable)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return writable
            ? root.CreateSubKey(StartupAppReader.ApprovedRoot + @"\StartupFolder", writable: true)
            : root.OpenSubKey(StartupAppReader.ApprovedRoot + @"\StartupFolder", writable: false);
    }
}
