using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Gradle's downloaded distributions (<c>wrapper\dists\&lt;name&gt;\&lt;hash&gt;</c>) go as whole hash folders or not at
/// all: a half-emptied distribution (its jars gone, its <c>.ok</c> marker still there) makes the wrapper believe it is
/// complete and fail. A hash folder is left alone when any file in it is inside the age window, and every one is left
/// alone while a Gradle daemon of this profile runs (it may be about to use a distribution).
/// </summary>
internal static class GradleDistributions
{
    /// <summary>Test seam for the daemon check. Per async flow; null looks at the real processes.</summary>
    internal static readonly AsyncLocal<bool?> DaemonRunningForTest = new();

    /// <summary>True when <paramref name="root"/> is the distributions folder the catalogue named (same spelling, case aside).</summary>
    internal static bool IsDistributionsRoot(string root, string distributions) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(distributions),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>The hash folders below <paramref name="distributions"/> that must stay: all of them while a daemon runs,
    /// otherwise the ones with a file inside the age window or one that cannot be judged.</summary>
    internal static IReadOnlyList<string> FindKeptFolders(
        string distributions, string gradleHome, TimeSpan minAge, DateTime nowUtc)
    {
        List<string> units;
        try
        {
            units = [];
            foreach (var named in Directory.EnumerateDirectories(distributions))
            {
                if (IsLink(named))
                    continue;

                units.AddRange(Directory.EnumerateDirectories(named).Where(unit => !IsLink(unit)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be listed cannot be judged: leave all of it alone.
            return [distributions];
        }

        if (DaemonRunning(gradleHome))
            return units;

        var cutoff = nowUtc - minAge;
        return [.. units.Where(unit => HoldsRecentFile(unit, cutoff))];
    }

    private static bool IsLink(string directory)
    {
        try
        {
            return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool HoldsRecentFile(string unit, DateTime cutoffUtc)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };

            var stamps = new FileSystemEnumerable<(DateTime Created, DateTime Written)>(
                unit,
                static (ref FileSystemEntry entry) => (entry.CreationTimeUtc.UtcDateTime, entry.LastWriteTimeUtc.UtcDateTime),
                options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
            };

            return stamps.Any(stamp => CleanupService.IsTooNew(stamp.Created, stamp.Written, cutoffUtc));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// True while a Gradle daemon of the profile's Gradle home is alive: its log <c>daemon-&lt;pid&gt;.out.log</c> names a
    /// process that is a Java runtime now. A log of a dead daemon, or one whose number a Java program reuses, only makes
    /// the check cautious. A daemon folder that cannot be read counts as a running daemon.
    /// </summary>
    internal static bool DaemonRunning(string gradleHome)
    {
        if (DaemonRunningForTest.Value is { } forced)
            return forced;

        try
        {
            var daemons = Path.Combine(gradleHome, "daemon");
            if (!Directory.Exists(daemons))
                return false;

            foreach (var log in Directory.EnumerateFiles(daemons, "daemon-*.out.log", SearchOption.AllDirectories))
            {
                var name = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(log));
                if (int.TryParse(name["daemon-".Length..], out var pid) && IsJavaProcess(pid))
                    return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsJavaProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName.StartsWith("java", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
