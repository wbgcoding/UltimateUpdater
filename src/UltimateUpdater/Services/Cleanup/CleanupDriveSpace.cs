using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Free space of the drives a cleanup run can touch. Pure helpers: the roots come from the ticked targets, the
/// numbers from the drive itself, and both reads sit behind a seam so tests never depend on the host disk.
/// </summary>
public static class CleanupDriveSpace
{
    /// <summary>Free bytes on <paramref name="root"/>, or null when it cannot be queried: a removed or unreadable volume must not throw here.</summary>
    public static long? FreeBytes(string root)
    {
        try
        {
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The drive Windows is installed on, as a root such as <c>C:\</c>.</summary>
    public static string SystemRoot() =>
        Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";

    /// <summary>True for a local fixed drive (a network share, a removable stick and a mapped drive are never reported).</summary>
    public static bool IsLocalFixed(string root)
    {
        try
        {
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The drive roots the ticked targets can change: the system drive first, then the distinct roots of every
    /// target's <see cref="CleanupTarget.DriveLetter"/>, <see cref="CleanupTarget.Directories"/> and
    /// <see cref="CleanupTarget.Files"/>, plus <paramref name="recycleBinRoots"/> for a ticked recycle bin (its
    /// folders are per drive and only known after the scan). Local fixed drives only; no disk query beyond the
    /// drive type, so it is cheap enough to ask on every tick.
    /// </summary>
    public static IReadOnlyList<string> AffectedRoots(
        IEnumerable<CleanupTarget> selected, IEnumerable<string>? recycleBinRoots = null, Func<string, bool>? isLocalFixed = null)
    {
        isLocalFixed ??= IsLocalFixed;
        var system = Normalize(SystemRoot());
        var roots = new List<string> { system };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { system };

        void Add(string? candidate)
        {
            var root = Normalize(candidate);
            if (root is null || !seen.Add(root))
                return;

            if (isLocalFixed(root))
                roots.Add(root);
        }

        foreach (var target in selected)
        {
            Add(target.DriveLetter);
            foreach (var directory in target.Directories)
                Add(directory);

            foreach (var file in target.Files)
                Add(file);

            if (target.Kind == CleanupKind.RecycleBin && recycleBinRoots is not null)
            {
                foreach (var root in recycleBinRoots)
                    Add(root);
            }
        }

        return roots;
    }

    /// <summary>"C:\" for "C:", "c:\Users\x" or "C:\"; null for a path with no drive letter root (UNC, relative, empty).</summary>
    internal static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 2 || path[1] != ':' || !char.IsAsciiLetter(path[0]))
            return null;

        return char.ToUpperInvariant(path[0]) + ":\\";
    }
}
