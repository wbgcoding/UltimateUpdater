using System.IO;
using static UltimateUpdater.Services.Cleanup.CustomTasks.CustomProtectedFolder;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

public enum CustomPathRole { Source, Destination }
public sealed record CustomPathVerdict(bool Allowed, string? ReasonKey, string? NormalizedPath);
internal sealed record CustomBlockedRoot(string Path, bool IncludeChildren = false, bool AllDeleteOnly = false);

public static class CustomCleanupPathValidator
{
    /// <summary>Resource key of the refusal for a source folder this account cannot list and delete in (a task without administrator rights).</summary>
    internal const string PathNeedsAdminReasonKey = "CustomTaskPathNeedsAdmin";

    private static readonly string[] DriveProtectedNames =
    [
        "$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "EFI", "PerfLogs",
        "$WinREAgent", "Windows.old", "$Windows.~BT", "$Windows.~WS",
        // Reachable with administrator rights on any drive: a second Windows, a program or Store package volume.
        "Program Files", "Program Files (x86)", "WindowsApps", "WpSystem", "Windows"
    ];

    public static CustomPathVerdict Validate(string? path, CustomPathRole role,
        CustomTaskFilterKind filter = CustomTaskFilterKind.All, CustomTaskAction action = CustomTaskAction.Delete,
        string? sourcePath = null, bool runElevated = false) =>
        Validate(path, role, filter, action, new CustomPathProbe(), sourcePath, runElevated);

    internal static IReadOnlyList<CustomBlockedRoot>? BlockedRoots(ICustomPathProbe probe, string driveRoot)
    {
        var windows = probe.GetFolder(CustomProtectedFolder.Windows);
        var programFiles = probe.GetFolder(ProgramFiles);
        var programData = probe.GetFolder(ProgramData);
        var profiles = probe.GetFolder(UserProfiles);
        var profile = probe.GetFolder(Profile);
        if (windows is null || programFiles is null || programData is null || profiles is null || profile is null ||
            probe.ReadProfileRoots(windows) is not { } profileRoots)
            return null;

        var roots = new List<CustomBlockedRoot>();
        void Add(string? path, bool below = false, bool allDeleteOnly = false)
        {
            if (!string.IsNullOrWhiteSpace(path))
                roots.Add(new(path, below, allDeleteOnly));
        }

        Add(driveRoot);
        foreach (var name in DriveProtectedNames)
            Add(Path.Combine(driveRoot, name), below: true);

        // On the system drive ProgramData and Users have exact rules of their own below (the root itself, other
        // accounts); on any other drive the whole folder is out of reach.
        if (!string.Equals(Path.GetPathRoot(windows), driveRoot, StringComparison.OrdinalIgnoreCase))
            foreach (var name in new[] { "ProgramData", "Users" })
                Add(Path.Combine(driveRoot, name), below: true);

        Add(windows, below: true);
        Add(programFiles, below: true);
        Add(probe.GetFolder(ProgramFilesX86), below: true);
        Add(probe.GetFolder(ProgramW6432), below: true);
        Add(probe.GetFolder(CommonProgramFilesX86), below: true);
        Add(programData);
        Add(Path.Combine(programData, "UltimateUpdater"), below: true);
        // Windows' own machine data and installer caches: an elevated task could otherwise empty Defender,
        // the Start menu or the caches every installed program needs to repair or uninstall itself.
        Add(Path.Combine(programData, "Microsoft"), below: true);
        Add(Path.Combine(programData, "Package Cache"), below: true);
        Add(profiles);
        Add(Path.Combine(profiles, "Public"));
        Add(Path.Combine(profiles, "Default"), below: true);
        Add(profile);
        foreach (var path in profileRoots)
            Add(path);

        var appData = Path.Combine(profile, "AppData");
        Add(appData);
        Add(Path.Combine(appData, "Local"));
        Add(Path.Combine(appData, "Roaming"));
        Add(Path.Combine(appData, "LocalLow"));
        Add(probe.GetFolder(LocalAppData));
        Add(probe.GetFolder(RoamingAppData));
        Add(probe.GetFolder(LocalAppDataLow));

        foreach (var folder in new[] { Desktop, Documents, Pictures, Music, Videos, Downloads, OneDrive })
            Add(probe.GetFolder(folder), allDeleteOnly: true);

        foreach (var folder in new[] { CustomProtectedFolder.Install, UserQuarantine, MachineQuarantine })
            Add(probe.GetFolder(folder), below: true);
        foreach (var ownData in probe.GetOwnDataRoots())
            Add(ownData, below: true);
        foreach (var volume in probe.ReadPackageVolumeRoots() ?? [])
            Add(volume, below: true);
        return roots;
    }

    internal static CustomPathVerdict Validate(string? path, CustomPathRole role, CustomTaskFilterKind filter,
        CustomTaskAction action, ICustomPathProbe probe, string? sourcePath = null, bool runElevated = false)
    {
        static CustomPathVerdict Refuse(string key) => new(false, key, null);
        // The recycle route stays unelevated only: the shell would put the files into the administrator's bin.
        if (runElevated && action == CustomTaskAction.RecycleBin)
            return Refuse("CustomTaskElevatedNoRecycle");
        if (string.IsNullOrWhiteSpace(path))
            return Refuse("CustomTaskPathNotAbsolute");

        var spelling = path.Replace('/', '\\');
        if (spelling.StartsWith(@"\\?\", StringComparison.Ordinal) || spelling.StartsWith(@"\\.\", StringComparison.Ordinal)
            || spelling.StartsWith(@"\??\", StringComparison.Ordinal))
            return Refuse("CustomTaskPathNotLocal");
        if (path.IndexOfAny(['*', '?']) >= 0 || spelling.Split('\\').Any(part => part == "..")
            || !Path.IsPathFullyQualified(path))
            return Refuse("CustomTaskPathNotAbsolute");
        if (spelling.StartsWith(@"\\", StringComparison.Ordinal))
            return Refuse("CustomTaskPathNotLocal");

        try
        {
            if (spelling.Length > 3 && spelling[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries)
                .Any(part => part != "." && (part.EndsWith('.') || part.EndsWith(' ') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)))
                return Refuse("CustomTaskPathNotAbsolute");

            var full = FullPathWithoutShortNameLookup(spelling);
            var root = Path.GetPathRoot(full);
            if (root is null || root.Length != 3 || root[1] != ':' || !char.IsAsciiLetter(root[0]) ||
                probe.DriveType(root) is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
                return Refuse("CustomTaskPathNotLocal");

            var existing = full;
            var suffix = new Stack<string>();
            while (true)
            {
                var attributes = probe.ReadAttributes(existing);
                if (attributes.HasValue && (attributes.Value & FileAttributes.ReparsePoint) != 0)
                    return Refuse("CustomTaskPathHasLink");
                if (attributes.HasValue && (attributes.Value & FileAttributes.Directory) != 0)
                    break;
                if (role == CustomPathRole.Source || attributes.HasValue)
                    return Refuse("CustomTaskPathMissing");
                var parent = Path.GetDirectoryName(existing);
                if (string.IsNullOrEmpty(parent) || parent == existing)
                    return Refuse("CustomTaskPathMissing");
                suffix.Push(Path.GetFileName(existing));
                existing = parent;
            }

            var expanded = probe.LongPath(existing);
            if (expanded is null)
                return Refuse(probe.HasLink(existing) ? "CustomTaskPathHasLink" : "CustomTaskPathMissing");
            if (probe.HasLink(existing))
                return Refuse("CustomTaskPathHasLink");
            if (suffix.Count > 0 && !probe.CanCreateDirectory(existing))
                return Refuse("CustomTaskPathMissing");
            while (suffix.Count > 0)
                expanded = Path.Combine(expanded, suffix.Pop());
            full = Path.TrimEndingDirectorySeparator(expanded);

            // A folder inside another account's profile gets the specific reason before the blocklist can name it.
            if (runElevated && TouchesOtherAccount(probe, full, insideOnly: true) is { } insideOther)
                return Refuse(insideOther);

            var roots = BlockedRoots(probe, root);
            if (roots is null || probe.IsOwnPath(full))
                return Refuse("CustomTaskPathBlocked");
            foreach (var entry in roots)
            {
                if (entry.AllDeleteOnly && (filter != CustomTaskFilterKind.All || action != CustomTaskAction.Delete))
                    continue;
                if (!Same(Path.GetPathRoot(entry.Path) ?? string.Empty, root))
                    continue;
                var blocked = FullPathWithoutShortNameLookup(entry.Path);
                blocked = probe.LongPath(blocked) ?? blocked;
                // A drive root is itself forbidden. Ordinary folders on that drive remain valid targets.
                var includeChildren = entry.IncludeChildren ||
                    (role == CustomPathRole.Destination && !entry.AllDeleteOnly && !Same(blocked, root));
                if (SameOrInside(blocked, full) || (includeChildren && SameOrInside(full, blocked)))
                    return Refuse("CustomTaskPathBlocked");
            }

            // Software identification tags (ISO 19770-2) live in ProgramData\regid.*; their names vary by vendor.
            if (probe.GetFolder(ProgramData) is { } dataFolder &&
                IsInsideRegidFolder(probe.LongPath(FullPathWithoutShortNameLookup(dataFolder)) ?? dataFolder, full))
                return Refuse("CustomTaskPathBlocked");

            // Administrator rights lift the "needs admin" rule only; the same guard keeps every other account's
            // profile out of reach, since an administrator could otherwise read and change all of them.
            if (runElevated && TouchesOtherAccount(probe, full, insideOnly: false) is { } other)
                return Refuse(other);

            if (role == CustomPathRole.Destination)
            {
                var source = Validate(sourcePath, CustomPathRole.Source, filter, action, probe, runElevated: runElevated);
                if (!source.Allowed)
                    return source;
                if (SameOrInside(full, source.NormalizedPath!) || SameOrInside(source.NormalizedPath!, full))
                    return Refuse("CustomTaskDestinationInsideSource");
            }
            if (role == CustomPathRole.Source && !runElevated && !probe.CanListAndDelete(full))
                return Refuse(PathNeedsAdminReasonKey);
            return new(true, null, full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            return Refuse("CustomTaskPathBlocked");
        }
    }

    private static bool IsInsideRegidFolder(string? programData, string full)
    {
        if (string.IsNullOrEmpty(programData))
            return false;
        var data = Path.TrimEndingDirectorySeparator(FullPathWithoutShortNameLookup(programData));
        if (!SameOrInside(full, data) || Same(full, data))
            return false;
        var first = full[(data.Length + 1)..].Split('\\', 2)[0];
        return first.StartsWith("regid.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Null when the folder is clear of every other account's profile; otherwise the reason to refuse it.
    /// A profile list that cannot be read refuses too: the answer must never be a guess.</summary>
    private static string? TouchesOtherAccount(ICustomPathProbe probe, string full, bool insideOnly)
    {
        var windows = probe.GetFolder(CustomProtectedFolder.Windows);
        if (windows is null || probe.ReadOtherAccountProfileRoots(windows) is not { } others)
            return "CustomTaskPathBlocked";

        foreach (var other in others)
        {
            var path = FullPathWithoutShortNameLookup(other);
            path = probe.LongPath(path) ?? path;
            if (SameOrInside(full, path) || (!insideOnly && SameOrInside(path, full)))
                return "CustomTaskPathOtherUser";
        }
        return null;
    }

    private static string FullPathWithoutShortNameLookup(string path)
    {
        // On Windows GetFullPath may read the disk when it sees a tilde. Leave short names to the probe.
        if (!path.Contains('~') && Path.IsPathFullyQualified(path))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        var spelling = path.Replace('/', '\\');
        var root = Path.GetPathRoot(spelling);
        if (root is null || root.Length != 3 || root[1] != ':' || !char.IsAsciiLetter(root[0]))
            throw new ArgumentException("Expected a fully qualified drive path.", nameof(path));

        var segments = new List<string>();
        foreach (var segment in spelling[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count-1);
            }
            else if (segment != ".")
            {
                segments.Add(segment);
            }
        }
        return root + string.Join('\\', segments);
    }

    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a),
        Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static bool SameOrInside(string path, string root) => Same(path, root) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
