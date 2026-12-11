using System.IO;

namespace UltimateUpdater.Services.Cleanup;

public static partial class RegistryCleanupScanner
{
    /// <summary>
    /// File.Exists as a 32-bit program would see it, too. This process is 64-bit, but WOW6432Node keys,
    /// SharedDLLs and many Run/CLSID entries were written by 32-bit installers: their "C:\Windows\System32\x.ocx"
    /// really lives in SysWOW64, and a %ProgramFiles% they stored expands to "Program Files" here instead of
    /// "Program Files (x86)". Judged by the 64-bit view alone, a working registration reads as broken and is
    /// offered for deletion; a file found in either view keeps the entry, so this can only reduce deletions.
    /// </summary>
    internal static bool ExistsInAnyView(string path) => ExistsInAnyView(path, IsRootReadyCached);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);

    private const uint InvalidFileAttributes = 0xFFFFFFFF;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;

    /// <summary>
    /// The real probe behind <see cref="ExistsInAnyView(string, Func{string, bool})"/>. <c>File.Exists</c>
    /// answers false for a file it merely may not look at (access denied on the file or a folder above it), so
    /// an entry pointing into a locked folder would read as deleted. Here only "file not found" and "path not
    /// found" mean missing; every other failure is "cannot tell" and counts as existing, because an entry is
    /// only ever deleted on proof of absence. A folder counts too: the probe asks about the name, not its kind.
    /// </summary>
    internal static bool ExistsByAttributes(string path) =>
        ExistsByAttributes(path, p =>
        {
            var attributes = GetFileAttributesW(p);
            return attributes != InvalidFileAttributes
                ? 0
                : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        });

    /// <summary>The testable core: <paramref name="queryError"/> returns 0 for "attributes read", else the
    /// Win32 error code.</summary>
    internal static bool ExistsByAttributes(string path, Func<string, int> queryError)
    {
        // Past MAX_PATH the plain Win32 name is refused with "path not found" although the file is there.
        // The prefix also switches off Win32 name normalisation, so the path is normalised first: an
        // unresolved "..", a forward slash or a trailing dot would otherwise name nothing and read as missing.
        string probe;
        try
        {
            probe = path.Length >= 240 && !path.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\" + Path.GetFullPath(path)
                : path;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return true;
        }

        var error = queryError(probe);
        return error != ErrorFileNotFound && error != ErrorPathNotFound;
    }

    /// <summary>
    /// The testable core of <see cref="ExistsInAnyView(string)"/>. A path on a drive or share that is not
    /// available right now (unplugged USB stick, disconnected network drive, unreachable UNC share) is UNKNOWN,
    /// never broken: <c>File.Exists</c> answers false for it exactly as for a deleted file, and judging by that
    /// would offer a working registration for deletion. Such a path, and any path the file system refuses to
    /// evaluate, therefore counts as existing.
    /// </summary>
    internal static bool ExistsInAnyView(string path, Func<string, bool> isRootReady) =>
        ExistsInAnyView(path, isRootReady, ExistsByAttributes);

    /// <summary>The same judgment with the file probe injected. A UNC path is decided before any probe: the
    /// answer is "exists" either way, and a probe would make the machine connect and authenticate to a server
    /// named by registry data, or stall on an unreachable one.</summary>
    internal static bool ExistsInAnyView(string path, Func<string, bool> isRootReady, Func<string, bool> existsByAttributes)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return true;

        try
        {
            if (existsByAttributes(path))
                return true;

            foreach (var (native, wow) in WowRedirectedFolders.Value)
            {
                if (path.StartsWith(native + @"\", StringComparison.OrdinalIgnoreCase)
                    && existsByAttributes(wow + path[native.Length..]))
                {
                    return true;
                }
            }

            return IsOnUnavailableLocation(path, isRootReady);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return true;
        }
    }

    /// <summary>
    /// True for a UNC path (a share can always be merely unreachable) and for a path whose root is not a
    /// ready, existing drive. A path without any root (relative) names no drive and is not judged here.
    /// </summary>
    internal static bool IsOnUnavailableLocation(string path, Func<string, bool> isRootReady)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return true;

        var root = Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root) && !isRootReady(root);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Ready, long Ticks)> RootReadiness
        = new(StringComparer.OrdinalIgnoreCase);

    private const long RootReadinessLifetimeMs = 30_000;

    private static bool IsRootReadyCached(string root)
    {
        var now = Environment.TickCount64;
        if (RootReadiness.TryGetValue(root, out var cached) && now - cached.Ticks < RootReadinessLifetimeMs)
            return cached.Ready;

        bool ready;
        try
        {
            ready = new DriveInfo(root).IsReady && Directory.Exists(root);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ready = false;
        }

        RootReadiness[root] = (ready, now);
        return ready;
    }

    private static readonly Lazy<(string Native, string Wow)[]> WowRedirectedFolders = new(() =>
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        (string Native, string Wow)[] pairs =
        [
            (windows.Length > 0 ? Path.Combine(windows, "System32") : string.Empty,
             windows.Length > 0 ? Path.Combine(windows, "SysWOW64") : string.Empty),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
             Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
             Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86)),
        ];
        return pairs
            .Where(p => p.Native.Length > 0 && p.Wow.Length > 0
                        && !string.Equals(p.Native, p.Wow, StringComparison.OrdinalIgnoreCase))
            .Select(p => (Path.TrimEndingDirectorySeparator(p.Native), Path.TrimEndingDirectorySeparator(p.Wow)))
            .ToArray();
    });

    /// <summary>
    /// Re-runs the same judgment <c>ScanXxx</c> applied to produce this finding, against whatever the registry
    /// says RIGHT NOW. False for anything that could not be re-confirmed: an entry the finding names that
    /// has vanished entirely is not "still broken", it is just gone, and there is nothing left to delete.
    /// </summary>
    private static bool IsStillBroken(RegistryFinding finding) =>
        finding is { Category: RegistryCleanupCategory.UninstallEntries, ValueName: null }
        && ReadDwordValue(finding.KeyPath, "SystemComponent") != 1
        && TryJudgeUninstallEntryBroken(finding.KeyPath, out _);
}
