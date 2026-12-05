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

    /// <summary>How far back an index file may have been written to belong to a test of this run.</summary>
    private static readonly TimeSpan RecentWindow = TimeSpan.FromHours(1);

    /// <summary>
    /// The bin entries standing for exactly <paramref name="originalPath"/>. Only index files written within the
    /// last hour are read: a test's own item was recycled seconds ago, and reading every index of a real bin with
    /// tens of thousands of items took minutes under load and stalled the suite.
    /// </summary>
    public static IReadOnlyList<RecycleBinItem> Find(string originalPath)
    {
        var sid = RecycleBinScanner.TryGetOwnSid();
        var root = Path.GetPathRoot(Path.GetFullPath(originalPath));
        if (sid is null || string.IsNullOrEmpty(root))
            return [];

        var folder = new DirectoryInfo(RecycleBinScanner.OwnBinFolder(root, sid));
        if (!folder.Exists)
            return [];

        var since = DateTime.UtcNow - RecentWindow;
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
        var found = new List<RecycleBinItem>();
        foreach (var index in folder.EnumerateFiles("$I*", options))
        {
            if (index.LastWriteTimeUtc < since)
                continue;

            try
            {
                if (!RecycleBinIndexParser.TryParse(File.ReadAllBytes(index.FullName), out var entry) || entry is null
                    || !string.Equals(entry.OriginalPath, originalPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var content = RecycleBinScanner.ContentPathFor(index.FullName);
                if (content is not null && (File.Exists(content) || Directory.Exists(content)))
                    found.Add(new RecycleBinItem(content, index.FullName, entry.OriginalPath, entry.SizeBytes, entry.DeletedAt));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Gone or locked since the listing: not one of ours to find.
            }
        }

        return found;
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
