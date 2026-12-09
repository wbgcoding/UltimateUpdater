using System.IO;

namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupSafety
{
    /// <summary>Test seam for the profile folder the Maven and Gradle rules are pinned to. Per async flow; null
    /// reads the signed-in user's own.</summary>
    internal static readonly AsyncLocal<string?> ProfileForTest = new();

    /// <summary>
    /// The folders of the developer caches whose names carry no "cache": Maven's local repository, Gradle's
    /// downloaded distributions and conda's package cache. Each is named exactly, never by a pattern:
    /// <c>&lt;own profile&gt;\.m2\repository</c>, <c>&lt;own profile&gt;\.gradle\wrapper\dists</c> and a folder
    /// <c>pkgs</c> that sits directly in a conda installation (its parent holds <c>conda-meta</c> and
    /// <c>condabin</c>). Only the name test is relaxed: the protected folders, the link checks and every other
    /// rule of the gate still apply, and a folder below one of these is not a match.
    /// </summary>
    internal static bool IsDeveloperCacheFolder(string fullPath, string profile)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        try
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
            var name = Path.GetFileName(path);
            if (name.Equals("pkgs", StringComparison.OrdinalIgnoreCase))
                return IsCondaPackageFolder(path);

            if (!name.Equals("repository", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("dists", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(profile))
                return false;

            var own = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
            if (IsDriveRootPath(own))
                return false;

            return string.Equals(path, Path.Combine(own, ".m2", "repository"), StringComparison.OrdinalIgnoreCase)
                || string.Equals(path, Path.Combine(own, ".gradle", "wrapper", "dists"), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                                       or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsCondaPackageFolder(string path)
    {
        var root = Path.GetDirectoryName(path);
        return root is not null
            && Path.GetPathRoot(root) is { } driveRoot
            && !string.Equals(Path.TrimEndingDirectorySeparator(driveRoot), root, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(Path.Combine(root, "conda-meta"))
            && Directory.Exists(Path.Combine(root, "condabin"));
    }

    private static bool IsDeveloperCacheFolder(string fullPath) =>
        IsDeveloperCacheFolder(fullPath, ProfileForTest.Value ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}
