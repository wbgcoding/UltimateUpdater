using System.IO;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.SelfUpdate;

public sealed partial class SelfUpdateService
{
    /// <summary>
    /// Removes downloaded setups an earlier update left behind. Only names this class itself produces
    /// qualify (<c>UltimateUpdater-</c>, 32 hex digits, <c>.exe</c>) and only once they are old enough that
    /// no setup can still be running from them. Reparse points are skipped, never followed, and a file
    /// that cannot be removed is logged and left, never thrown.
    /// </summary>
    internal static void SweepStaleDownloads(string tempDirectory, TimeSpan minimumAge, LoggingService logging)
    {
        try
        {
            var cutoff = DateTime.UtcNow - minimumAge;
            foreach (var path in Directory.EnumerateFiles(tempDirectory, "UltimateUpdater-*.exe"))
            {
                if (!DownloadNamePattern().IsMatch(Path.GetFileName(path)))
                    continue;

                try
                {
                    var info = new FileInfo(path);
                    if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LastWriteTimeUtc > cutoff)
                        continue;

                    info.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logging.Warn($"Could not remove an old update download: {ex.Message}");
                }
            }

            // The current layout: one fresh staging folder per download, holding the setup. The setup file
            // goes by the same name and age rules; the folder only when it is then empty (non-recursive).
            foreach (var folder in Directory.EnumerateDirectories(tempDirectory, StagingFolderPrefix + "*"))
            {
                if (!StagingFolderPattern().IsMatch(Path.GetFileName(folder)))
                    continue;

                try
                {
                    var folderInfo = new DirectoryInfo(folder);
                    if (folderInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        continue;

                    foreach (var file in folderInfo.EnumerateFiles("UltimateUpdater-*.exe"))
                    {
                        if (DownloadNamePattern().IsMatch(file.Name)
                            && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                            && file.LastWriteTimeUtc <= cutoff)
                            file.Delete();
                    }

                    if (folderInfo.LastWriteTimeUtc <= cutoff && !folderInfo.EnumerateFileSystemInfos().Any())
                        folderInfo.Delete(recursive: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logging.Warn($"Could not remove an old update download folder: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logging.Warn($"Could not look for old update downloads: {ex.Message}");
        }
    }

    [GeneratedRegex(@"^UltimateUpdater-[0-9a-fA-F]{32}\.exe$", RegexOptions.CultureInvariant)]
    private static partial Regex DownloadNamePattern();

    [GeneratedRegex(@"^UltimateUpdater-update-[0-9a-fA-F]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex StagingFolderPattern();

    /// <summary>Deletes the leftover from a previous portable update; safe to call on every start.</summary>
    public static void CleanupPreviousUpdate()
    {
        var currentPath = Environment.ProcessPath;
        if (currentPath is not null)
            TryDelete(currentPath + ".old");
    }
}
