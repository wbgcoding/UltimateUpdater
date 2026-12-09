using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace UltimateUpdater.Services.Branding;

public sealed partial class IconCacheService
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, int count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>
    /// ExtractIconEx rather than ExtractAssociatedIcon: it honours the index in "app.exe,3" and reads icon and
    /// library files, which DisplayIcon points at as often as at an executable.
    /// </summary>
    private static BitmapSource? ExtractIconBitmap(IconSource source)
    {
        var large = new IntPtr[1];

        try
        {
            if (ExtractIconEx(source.Path, source.Index, large, null, 1) <= 0 || large[0] == IntPtr.Zero)
                return FromAssociatedIcon(source.Path);

            try
            {
                var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                    large[0], System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                return bitmap;
            }
            finally
            {
                DestroyIcon(large[0]);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or ExternalException)
        {
            return null;
        }
    }

    private static BitmapSource? FromAssociatedIcon(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null)
                return null;

            var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or ExternalException)
        {
            return null;
        }
    }

    internal static BitmapSource? LoadImageFile(string path)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 64;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            // The image belongs to the app being shown, not to us: no icon, never a delete.
            return null;
        }
    }

    /// <summary>
    /// A cached file written more than <see cref="MaxCacheAgeDays"/> ago counts as a miss and is written anew by
    /// the caller. The access time cannot decide this: every hit refreshes it, so an app that changed its icon
    /// would keep the old one for as long as its row keeps appearing.
    /// </summary>
    internal static BitmapSource? TryLoadFromDisk(string path)
    {
        if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-MaxCacheAgeDays))
            return null;

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();

            TrySetLastAccess(path);
            return bitmap;
        }
        catch (Exception ex) when (ex is NotSupportedException or FormatException)
        {
            // Our own cache file, but not a decodable image (truncated write, disk damage). Dropping it lets the
            // next lookup re-resolve the icon instead of failing on the same bytes forever.
            FileDeletion.TryDelete(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Only feeds the age-based cleanup, so failing to stamp it is not worth reporting.</summary>
    private static void TrySetLastAccess(string path)
    {
        try
        {
            File.SetLastAccessTime(path, DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort housekeeping only.
        }
    }

    /// <summary>
    /// Written beside the target and moved into place: encoding a PNG straight into the cache path would
    /// leave a partial file that another row asking for the same icon could load and cache in memory for the
    /// rest of the session. A move is atomic enough that a reader sees either the old file or the complete
    /// new one.
    /// </summary>
    private static void SaveToDisk(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        AtomicFile.Write(path, encoder.Save);
    }

    /// <summary>Runs from the constructor and periodically from a write (see
    /// <see cref="CleanupEveryNWrites"/>), so it must not throw whatever the cache directory looks like, and
    /// must tolerate running concurrently with itself (TryDelete swallows an already-gone file).</summary>
    private void CleanupCache()
    {
        try
        {
            var directory = new DirectoryInfo(AppPaths.IconCacheDirectory);
            var cutoff = DateTime.Now.AddDays(-MaxCacheAgeDays);

            foreach (var file in FilesOlderThan(directory.GetFiles("*.png"), cutoff))
                TryDelete(file);

            foreach (var file in FilesOverByteBudget(directory.GetFiles("*.png"), MaxCacheBytes))
                TryDelete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _logging.Warn($"Icon cache cleanup failed: {ex.Message}");
        }
    }

    /// <summary>Pure selection logic, split out so the disk-cap eviction order can be unit-tested without
    /// touching the real cache directory.</summary>
    internal static IEnumerable<FileInfo> FilesOlderThan(IEnumerable<FileInfo> files, DateTime cutoff) =>
        files.Where(f => f.LastAccessTime < cutoff);

    /// <summary>Oldest-accessed first, until the running total (starting from ALL files, not just the
    /// ones returned) is back under <paramref name="maxBytes"/>: a soft LRU-by-access-time bound.</summary>
    internal static IEnumerable<FileInfo> FilesOverByteBudget(IEnumerable<FileInfo> files, long maxBytes)
    {
        var ordered = files.OrderBy(f => f.LastAccessTime).ToList();
        var totalBytes = ordered.Sum(f => f.Length);

        foreach (var file in ordered)
        {
            if (totalBytes <= maxBytes)
                yield break;
            totalBytes -= file.Length;
            yield return file;
        }
    }

    /// <summary>One file we may not delete must not abort the whole sweep.</summary>
    private static void TryDelete(FileInfo file) => FileDeletion.TryDelete(file.FullName);

    /// <summary>The file name (without extension) the icon for one row is cached under.</summary>
    /// <summary>
    /// A readable prefix for anyone looking in the folder, then a hash of the exact ids: two ids that differ only
    /// in a character a file name cannot hold ("bucket/app", "bucket_app") get different files, and a very long
    /// id stays a short path.
    /// </summary>
    internal static string CacheKey(string sourceId, string itemId)
    {
        var readable = SanitizeKey(itemId);
        if (readable.Length > MaxReadableKeyChars)
            readable = readable[..MaxReadableKeyChars];

        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{sourceId}\0{itemId}")));

        return $"{CacheKeyVersion}_{SanitizeKey(sourceId)}_{readable}_{hash[..12]}".ToLowerInvariant();
    }

    private const int MaxReadableKeyChars = 40;

    private static string SanitizeKey(string key)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = key.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }
}
