using System.IO;

namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupSafety
{
    /// <summary>
    /// The folders of this app's own data that a cleanup row may empty, spelled out from the three roots the app
    /// resolved once (the local folder, the data folder and the default registry backup folder). They are passed in,
    /// never read here: this type also runs inside the elevated worker, which must not touch <c>AppPaths</c>, and in
    /// the worker no roots are ever registered, so every rule below stays closed there.
    /// </summary>
    internal sealed class OwnDataRoots
    {
        private OwnDataRoots(string localDirectory, string dataDirectory, string registryBackupFolder)
        {
            LogsFolder = Path.Combine(localDirectory, "logs");
            LogArchiveFolder = Path.Combine(LogsFolder, "archive");
            IconCacheFolder = Path.Combine(localDirectory, "cache", "icons");
            RegistryBackupFolder = registryBackupFolder;
            DriverBackupFolder = Path.Combine(dataDirectory, "driver-backups");
        }

        /// <summary>The folder of the day logs; the crash dumps sit directly in it, the archive below it.</summary>
        public string LogsFolder { get; }

        public string LogArchiveFolder { get; }

        public string IconCacheFolder { get; }

        public string RegistryBackupFolder { get; }

        /// <summary>The user-readable copy of the driver backups; the admin-owned originals in ProgramData are never named.</summary>
        public string DriverBackupFolder { get; }

        /// <summary>The folders a cleanup row may be pointed at, each exactly. Never a parent such as the data folder.</summary>
        public IEnumerable<string> CleanableFolders =>
            [LogArchiveFolder, IconCacheFolder, RegistryBackupFolder, DriverBackupFolder];

        /// <summary>Null when a root is missing, relative or a drive root, or when the backup folder is not the one
        /// named <c>registry-backups</c> (a folder the user picked elsewhere is never touched).</summary>
        public static OwnDataRoots? TryCreate(string? localDirectory, string? dataDirectory, string? registryBackupFolder)
        {
            var local = Normalize(localDirectory);
            var data = Normalize(dataDirectory);
            var registry = Normalize(registryBackupFolder);
            if (local is null || data is null || registry is null)
                return null;

            if (!Path.GetFileName(registry).Equals("registry-backups", StringComparison.OrdinalIgnoreCase))
                return null;

            return new OwnDataRoots(local, data, registry);
        }

        private static string? Normalize(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                return null;

            try
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                return IsDriveRootPath(full) ? null : full;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }
    }

    /// <summary>Test seam for the roots of the app's own data. Per async flow; null reads the registered ones.</summary>
    internal static readonly AsyncLocal<OwnDataRoots?> OwnDataRootsForTest = new();

    private static volatile OwnDataRoots? registeredOwnDataRoots;

    /// <summary>Called by the catalogue, in the app's own process only, once it has resolved where its data lives.</summary>
    internal static void RegisterOwnDataRoots(OwnDataRoots roots) => registeredOwnDataRoots = roots;

    private static OwnDataRoots? CurrentOwnDataRoots => OwnDataRootsForTest.Value ?? registeredOwnDataRoots;

    /// <summary>
    /// True for exactly the places the app's own data rows may touch: the log archive, the icon cache, the registry
    /// backup folder and the data folder's driver backups (each the folder itself), and a crash dump lying directly in
    /// the logs folder. Everything else, the data folder and the local folder themselves, today's logs, the settings
    /// file, the histories and the quarantine included, is refused. Lets such a folder past the temp-or-cache name rule
    /// only; every other rule of the gate still applies.
    /// </summary>
    internal static bool IsOwnDataCleanupPath(string path) => IsOwnDataCleanupPath(path, CurrentOwnDataRoots);

    internal static bool IsOwnDataCleanupPath(string path, OwnDataRoots? roots)
    {
        if (roots is null || string.IsNullOrWhiteSpace(path))
            return false;

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (roots.CleanableFolders.Any(folder => SamePath(full, folder)))
            return true;

        return Path.GetDirectoryName(full) is { } parent
            && SamePath(parent, roots.LogsFolder)
            && IsCrashDumpName(Path.GetFileName(full));
    }

    /// <summary>
    /// The file rule behind <see cref="IsDeletableFile"/> for the app's own data: below the log archive only archives,
    /// below the registry backup folder only files named like a registry backup, and in the logs folder only crash
    /// dumps (never the day's log). True for every file outside these folders, which other rules judge.
    /// </summary>
    private static bool IsOwnDataFileAllowed(string filePath)
    {
        if (CurrentOwnDataRoots is not { } roots)
            return true;

        string full;
        try
        {
            full = Path.GetFullPath(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        var name = Path.GetFileName(full);
        if (IsBelow(full, roots.LogArchiveFolder))
            return Path.GetExtension(name).Equals(".zip", StringComparison.OrdinalIgnoreCase);

        if (IsBelow(full, roots.RegistryBackupFolder))
            return RegistryBackupService.BackupMoment(name) is not null;

        if (IsBelow(full, roots.LogsFolder))
            return Path.GetDirectoryName(full) is { } parent && SamePath(parent, roots.LogsFolder) && IsCrashDumpName(name);

        return true;
    }

    /// <summary>
    /// <see cref="IsOwnPath"/>, except for the app's own data rows. A portable copy keeps its logs, dumps, icon cache and
    /// backups under <c>data</c> beside the exe, inside the program's own folder, so the plain own-path rule would refuse
    /// every one of those rows. Exactly the folders of <see cref="OwnDataRoots.CleanableFolders"/> (and what lies below
    /// them) and a crash dump directly in the logs folder are let through, and only while no protected path (the
    /// extraction folder, the program's folder itself) lies at or below that folder. The program's folder, the data
    /// folder, today's logs and the settings stay refused.
    /// </summary>
    internal static bool IsOwnPathOutsideOwnData(string path)
    {
        if (!IsOwnPath(path))
            return false;

        if (CurrentOwnDataRoots is not { } roots)
            return true;

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        foreach (var folder in roots.CleanableFolders)
        {
            if (SamePath(full, folder) || IsBelow(full, folder))
                return HoldsProtectedPath(folder);
        }

        if (Path.GetDirectoryName(full) is { } parent
            && SamePath(parent, roots.LogsFolder)
            && IsCrashDumpName(Path.GetFileName(full)))
        {
            return HoldsProtectedPath(roots.LogsFolder) || CurrentOwnPaths.Any(own => SamePath(own, full));
        }

        return true;
    }

    /// <summary>True when a protected path is this folder or lies below it (emptying the folder would take it along).</summary>
    private static bool HoldsProtectedPath(string folder) =>
        CurrentOwnPaths.Any(own => SamePath(own, folder) || IsBelow(own, folder));

    private static bool IsCrashDumpName(string name) =>
        name.StartsWith(CrashDumpWriter.Prefix, StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(CrashDumpWriter.Extension, StringComparison.OrdinalIgnoreCase);

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsBelow(string full, string folder) =>
        full.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
