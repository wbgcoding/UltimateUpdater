using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// Takes a test's own leftovers out of the real recycle bin again. A test that moves a scratch item to the bin
/// leaves it there for good otherwise, and the app's own bin scan then sees the junk. Only items whose original
/// path is exactly the one the test made up (a unique <c>wu-recyclebin-</c> name) are removed, and only through
/// the gate that accepts nothing outside the user's own bin folder; every other item is left as it was.
/// </summary>
internal static class RecycledItemCleanup
{
    private const string OwnNamePrefix = "wu-recyclebin-";

    /// <summary>The bin entries standing for exactly <paramref name="originalPath"/>.</summary>
    public static IReadOnlyList<RecycleBinItem> Find(string originalPath)
    {
        var sid = RecycleBinScanner.TryGetOwnSid();
        var root = Path.GetPathRoot(Path.GetFullPath(originalPath));
        if (sid is null || string.IsNullOrEmpty(root)
            || !RecycleBinScanner.TryEnumerate(root, sid, CancellationToken.None, out var items))
        {
            return [];
        }

        return items
            .Where(i => string.Equals(i.OriginalPath, originalPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>Deletes the content and index of every bin entry for <paramref name="originalPath"/>, nothing else.</summary>
    public static void Remove(string originalPath)
    {
        if (!Path.GetFileName(originalPath).StartsWith(OwnNamePrefix, StringComparison.Ordinal))
            throw new ArgumentException("Only a scratch item made by a test may be removed from the recycle bin.", nameof(originalPath));

        var sid = RecycleBinScanner.TryGetOwnSid();
        foreach (var item in Find(originalPath))
        {
            if (!CleanupSafety.IsInsideOwnRecycleBin(item.ContentPath, sid)
                || !CleanupSafety.IsInsideOwnRecycleBin(item.IndexPath, sid))
            {
                continue;
            }

            try
            {
                if (Directory.Exists(item.ContentPath))
                    Directory.Delete(item.ContentPath, recursive: true);
                else
                    File.Delete(item.ContentPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left for the final assertion of the test to name.
            }

            try
            {
                File.Delete(item.IndexPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
