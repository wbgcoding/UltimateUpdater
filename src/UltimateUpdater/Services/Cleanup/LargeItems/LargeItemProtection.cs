using System.IO;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Services.Cleanup.LargeItems;

/// <summary>
/// Decides which entries of the "What else is big?" list may be looked at only. The path validator of custom
/// cleanup tasks does the real work (drive roots, Windows and program folders, profile roots, other accounts,
/// links, the app's own data and quarantine); on top of it everything below the Windows folder, Program Files
/// and the profile's AppData folder is protected too, because a file there belongs to Windows, a program or
/// the account's settings even where the validator would allow a task to clean it.
/// Fail closed: a path that cannot be judged is protected.
/// </summary>
internal static class LargeItemProtection
{
    /// <summary>
    /// True when the entry must not be offered for deletion. A folder is judged as a task source; a file
    /// through its parent folder with a size filter, so a file inside Downloads or Documents is deletable while
    /// the folder itself is not, and a file directly in a drive or profile root stays protected.
    /// </summary>
    internal static bool IsProtected(string path, bool isFolder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                return true;

            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (SystemAreas().Any(area => IsSameOrInside(full, area)))
                return true;

            if (CleanupSafety.IsOwnPath(full) || (isFolder && CleanupSafety.ContainsOwnPath(full)))
                return true;

            var verdict = isFolder
                ? CustomCleanupPathValidator.Validate(full, CustomPathRole.Source)
                : CustomCleanupPathValidator.Validate(
                    Path.GetDirectoryName(full), CustomPathRole.Source, CustomTaskFilterKind.LargerThan);
            return !verdict.Allowed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            return true;
        }
    }

    private static IEnumerable<string> SystemAreas()
    {
        var profile = KnownFolderPaths.Profile();
        var folders = new[]
        {
            KnownFolderPaths.Windows(),
            KnownFolderPaths.ProgramFiles(),
            KnownFolderPaths.ProgramFilesX86(),
            Environment.GetEnvironmentVariable("ProgramW6432"),
            string.IsNullOrWhiteSpace(profile) ? null : Path.Combine(profile, "AppData"),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            KnownFolderPaths.LocalAppDataLow(),
        };

        foreach (var folder in folders)
            if (!string.IsNullOrWhiteSpace(folder))
                yield return Path.TrimEndingDirectorySeparator(folder);
    }

    private static bool IsSameOrInside(string path, string root) =>
        string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
