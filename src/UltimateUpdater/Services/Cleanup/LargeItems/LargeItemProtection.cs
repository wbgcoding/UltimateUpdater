using System.IO;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Services.Cleanup.LargeItems;

/// <summary>
/// Decides which entries of the "What else is big?" list may be looked at only. The path validator of custom
/// cleanup tasks does the real work (drive roots, Windows and program folders, profile roots, other accounts,
/// links, the app's own data and quarantine); on top of it everything below the Windows folder, Program Files
/// and the profile's AppData folder is protected too, because a file there belongs to Windows, a program or
/// the account's settings even where the validator would allow a task to clean it.
/// The final path of the item (what a handle on it reports) is judged as well, so an alias such as a subst drive
/// cannot hide a protected place. Fail closed: a path that cannot be judged is protected.
/// </summary>
internal static class LargeItemProtection
{
    private const uint FileReadAttributes = 0x80;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint FlagBackupSemantics = 0x02000000;
    private const uint FlagOpenReparsePoint = 0x00200000;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;

    /// <summary>
    /// True when the entry must not be offered for deletion. A folder is judged as a task source; a file
    /// through its parent folder with a size filter, so a file inside Downloads or Documents is deletable while
    /// the folder itself is not, and a file directly in a drive or profile root stays protected.
    /// </summary>
    internal static bool IsProtected(string path, bool isFolder) => IsProtected(path, isFolder, FinalPathOfItem);

    /// <summary>
    /// <see cref="IsProtected(string, bool)"/> with the resolver of the final path injected. The path as given is
    /// judged first; then the item is resolved to the path the system really reaches it by (a drive made with
    /// subst, a link in the way, an 8.3 name) and that path is judged the same way, so an alias of the system
    /// drive or of a protected folder never passes. A resolver that answers null (unreadable) protects.
    /// </summary>
    internal static bool IsProtected(string path, bool isFolder, Func<string, string?> resolveFinalPath)
    {
        if (IsProtectedAsGiven(path, isFolder))
            return true;

        try
        {
            var given = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var final = resolveFinalPath(given);
            if (final is null)
                return true;

            return !string.Equals(final, given, StringComparison.OrdinalIgnoreCase) && IsProtectedAsGiven(final, isFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            return true;
        }
    }

    /// <summary>
    /// The path the system reaches the item at (<c>GetFinalPathNameByHandle</c> on a handle opened as the item
    /// itself, no prefix). An item that is not there is judged as given (nothing to resolve; the delete finds it
    /// gone); any other open failure, a network target or an unreadable path gives null.
    /// </summary>
    private static string? FinalPathOfItem(string fullPath)
    {
        using var handle = CleanupNative.CreateFileW(VerifiedDelete.ToExtendedPath(fullPath), FileReadAttributes, ShareAll,
            IntPtr.Zero, OpenExisting, FlagBackupSemantics | FlagOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            return error is ErrorFileNotFound or ErrorPathNotFound ? fullPath : null;
        }

        var final = VerifiedDelete.FinalPathOf(handle);
        if (final is null || final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return null;

        return Path.TrimEndingDirectorySeparator(final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..] : final);
    }

    private static bool IsProtectedAsGiven(string path, bool isFolder)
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
