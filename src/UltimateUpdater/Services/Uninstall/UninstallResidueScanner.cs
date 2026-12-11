using System.IO;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Services.Uninstall;

public enum UninstallResidueKind
{
    Service,
    Task,
    Autostart,
}

/// <summary>A service, scheduled task or autostart entry that still starts a file inside the folder of a removed program.</summary>
/// <param name="Entry">The removed program it belongs to.</param>
public sealed record UninstallResidue(
    InstalledProgramEntry Entry, UninstallResidueKind Kind, string Name, string ExecutablePath, bool Enabled);

/// <summary>
/// After a removal: which services, scheduled tasks and autostart entries still point into the program's old install
/// folder. It reads the same lists as the Startup window (<see cref="IStartupInventory"/>) and changes nothing; turning an
/// entry off is that window's job. An item counts only when its executable lies inside a recorded, non-empty install
/// location of a removed program, never by name alone.
/// </summary>
public sealed class UninstallResidueScanner(IStartupInventory inventory, LoggingService logging)
{
    /// <summary>
    /// The residue of the removed programs, each item once, under the program whose folder holds it (the deepest one when
    /// folders nest). A list that cannot be read is logged and skipped; an empty result is a normal answer.
    /// </summary>
    public Task<IReadOnlyList<UninstallResidue>> FindAsync(
        IReadOnlyList<InstalledProgramEntry> removed, CancellationToken cancellationToken) =>
        FindAsync(removed, null, cancellationToken);

    /// <summary>
    /// As above, but an item whose executable lies in a folder that a program still installed claims is not residue: the
    /// removed program shared that folder with a live one, and the live program's service or task must not be offered for
    /// removal. The deeper claim wins; on a tie the installed program keeps it.
    /// </summary>
    internal async Task<IReadOnlyList<UninstallResidue>> FindAsync(
        IReadOnlyList<InstalledProgramEntry> removed, LeftoverClaims? installed, CancellationToken cancellationToken)
    {
        var folders = removed
            .Select(entry => (Entry: entry, Folder: SafeFolder(entry.InstallLocation)))
            .Where(pair => pair.Folder is not null)
            .Select(pair => (pair.Entry, Folder: pair.Folder!))
            .ToList();
        if (folders.Count == 0)
            return [];

        var installedFolders = (installed?.Paths ?? [])
            .Select(SafeFolder)
            .OfType<string>()
            .ToList();

        var reads = await Task.WhenAll(
            ReadAsync(inventory.ReadAppsAsync, UninstallResidueKind.Autostart, cancellationToken),
            ReadAsync(inventory.ReadServicesAsync, UninstallResidueKind.Service, cancellationToken),
            ReadAsync(inventory.ReadTasksAsync, UninstallResidueKind.Task, cancellationToken)).ConfigureAwait(false);

        var found = new List<UninstallResidue>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (kind, entries) in reads)
        {
            foreach (var item in entries)
            {
                if (FullPath(item.ExecutablePath) is not { } executable)
                    continue;

                var match = folders
                    .Where(pair => IsInside(executable, pair.Folder))
                    .OrderByDescending(pair => pair.Folder.Length)
                    .Select(pair => (pair.Entry, pair.Folder))
                    .FirstOrDefault();
                if (match.Entry is not { } owner)
                    continue;

                if (installedFolders.Any(folder => folder.Length >= match.Folder.Length && IsInside(executable, folder)))
                    continue;

                var name = string.IsNullOrWhiteSpace(item.DisplayName) ? item.Name : item.DisplayName;
                if (seen.Add($"{owner.Key}|{kind}|{item.Id}"))
                    found.Add(new UninstallResidue(owner, kind, name, executable, item.Enabled));
            }
        }

        return found;
    }

    private async Task<(UninstallResidueKind Kind, IReadOnlyList<StartupEntry> Entries)> ReadAsync(
        Func<CancellationToken, Task<IReadOnlyList<StartupEntry>>> read, UninstallResidueKind kind, CancellationToken cancellationToken)
    {
        try
        {
            return (kind, await read(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logging.Warn($"Uninstaller: the {kind} list could not be read for the leftover check: {ex.GetType().Name}.");
            return (kind, []);
        }
    }

    /// <summary>True when <paramref name="path"/> lies below <paramref name="folder"/>: the folder's name followed by a separator, so "Foo" never covers "FooBar".</summary>
    internal static bool IsInside(string path, string folder) =>
        path.Length > folder.Length
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && path[folder.Length] == Path.DirectorySeparatorChar;

    /// <summary>The recorded install folder as a full path without a trailing separator, or null when there is none worth matching (empty, relative, a drive root or a shared system folder).</summary>
    internal static string? SafeFolder(string? location)
    {
        var folder = FullPath(location);
        if (folder is null || folder.Length <= Path.GetPathRoot(folder)?.Length)
            return null;

        return SharedFolders.Value.Contains(folder) ? null : folder;
    }

    private static string? FullPath(string? path)
    {
        var text = InstallPath.Normalize(path);
        if (string.IsNullOrWhiteSpace(text) || !Path.IsPathFullyQualified(text))
            return null;

        try
        {
            return Path.GetFullPath(text).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>Folders that hold many programs: a record that names one of them would match everything below it.</summary>
    private static readonly Lazy<HashSet<string>> SharedFolders = new(() =>
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile,
                     Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
                     Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86,
                     Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
                     Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
                 })
        {
            var path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (!string.IsNullOrEmpty(path))
                set.Add(path.TrimEnd(Path.DirectorySeparatorChar));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        foreach (var path in new[]
                 {
                     programFiles.Length > 0 ? Path.Combine(programFiles, "WindowsApps") : "",
                     local.Length > 0 ? Path.Combine(local, "Programs") : "",
                     profile.Length > 0 ? Path.Combine(profile, "Downloads") : "",
                 })
        {
            if (path.Length > 0)
                set.Add(path.TrimEnd(Path.DirectorySeparatorChar));
        }

        return set;
    });
}
