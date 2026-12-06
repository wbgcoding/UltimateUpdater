using System.IO;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

/// <summary>
/// The folders that hold the app's own data, worked out WITHOUT <c>AppPaths</c>: its static initialiser follows the
/// user-writable pointer file, creates folders and runs a write probe, none of which may happen in the elevated
/// worker. Everything here only reads: no folder is created, no file is written, an unreadable pointer is ignored.
/// </summary>
internal static class CustomOwnDataRoots
{
    private const string PointerFileName = "datapath.txt";
    private const string DataFolderName = "UltimateUpdater";

    /// <summary>Same cap as the real pointer reader: a bigger file reads like a missing one.</summary>
    private const long MaxPointerBytes = 128 * 1024;

    /// <summary>The default roaming and local data folders, the portable <c>data</c> folder beside the exe and the
    /// folder a pointer file names (both possible pointer locations are read, blocking more is the safe side).</summary>
    internal static IReadOnlyList<string> Read(string roamingAppData, string localAppData, string baseDirectory)
    {
        var roots = new List<string>();
        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path))
                roots.Add(path);
        }

        if (!string.IsNullOrWhiteSpace(roamingAppData))
            Add(Path.Combine(roamingAppData, DataFolderName));
        if (!string.IsNullOrWhiteSpace(localAppData))
            Add(Path.Combine(localAppData, DataFolderName));
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            Add(Path.Combine(baseDirectory, "data"));
            Add(ReadPointer(Path.Combine(baseDirectory, PointerFileName)));
        }
        if (!string.IsNullOrWhiteSpace(roamingAppData))
            Add(ReadPointer(Path.Combine(roamingAppData, DataFolderName, PointerFileName)));
        return roots;
    }

    /// <summary>The target a pointer file names, or null when it is missing, too big, unreadable or not a
    /// fully qualified path. Opens read-only with a bounded read and never creates anything.</summary>
    internal static string? ReadPointer(string pointerPath)
    {
        try
        {
            using var stream = new FileStream(pointerPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is 0 or > MaxPointerBytes)
                return null;

            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd().Trim();
            return text.Length > 0 && Path.IsPathFullyQualified(text) ? text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }
}
