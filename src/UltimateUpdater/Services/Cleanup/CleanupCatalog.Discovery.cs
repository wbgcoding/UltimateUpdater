using System.IO;
using Microsoft.Win32;

namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupCatalog
{
    /// <summary>
    /// Gives every target sole ownership of its own bytes. Some of the catalogue's directories nest inside
    /// each other. %TEMP%\chocolatey belongs to the package-manager cache but sits inside "user-temp",
    /// and without this the outer target both counted and deleted the inner one's content, so deselecting
    /// the inner target protected nothing and selecting both counted the same megabytes twice.
    /// The inner path wins: whoever named it exactly is the target that owns it.
    /// </summary>
    internal static IReadOnlyList<CleanupTarget> WithDisjointPaths(IReadOnlyList<CleanupTarget> targets)
    {
        var owned = targets
            .SelectMany(target => target.Directories.Concat(target.Files).Select(directory => (target.Id, Directory: directory)))
            .ToList();

        return targets.Select(target =>
        {
            // The sweep discovers its folders at run time, so which of them overlap a fixed target cannot
            // be worked out here; it simply yields to all of them. Everything the catalogue names
            // explicitly belongs to the target that names it.
            var excluded = target.Kind == CleanupKind.AppCacheSweep
                ? owned.Select(other => other.Directory).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : owned
                    .Where(other => !string.Equals(other.Id, target.Id, StringComparison.Ordinal))
                    .Where(other => target.Directories.Any(mine => IsStrictlyInside(other.Directory, mine)))
                    .Select(other => other.Directory)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

            return excluded.Count == 0
                ? target
                : target with
                {
                    ExcludedDirectories = target.ExcludedDirectories.Concat(excluded)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                };
        }).ToList();
    }

    /// <summary>True when <paramref name="path"/> sits below <paramref name="root"/>, not when it IS it.</summary>
    private static bool IsStrictlyInside(string path, string root) =>
        path.StartsWith(
            Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The real, gathered facts about one drive, kept deliberately apart from any WMI or
    /// <see cref="DriveInfo"/> call so <see cref="BuildDriveDefragTargets"/> can be driven from fabricated
    /// data in a test. <paramref name="Letter"/> carries no trailing separator (e.g. "C:").
    /// </summary>
    internal readonly record struct DriveFacts(
        string Letter, string VolumeLabel, DriveType DriveType, long TotalSize, DriveMediaType MediaType, bool IsUsb);

    /// <summary>
    /// One target PER drive whose media type could actually be determined:
    /// "never guess between the two" means a drive <see cref="DriveMediaTypeReader"/> could not classify at
    /// all is still never offered, not shown with a placeholder action word, but a drive found and answering
    /// with no specific media type (<see cref="DriveMediaType.Unspecified"/>) now gets its own row, and a
    /// USB-attached drive gets one even where <see cref="DriveInfo.DriveType"/> reports it as
    /// <see cref="DriveType.Removable"/> rather than <see cref="DriveType.Fixed"/>. Off by
    /// default, like every elevation target that reports no freed bytes; unlike them, a real risk of a
    /// MULTI-HOUR run is why this one starts off even though its own risk level is only "considered", same
    /// as system repair. The command stays <c>defrag &lt;letter&gt; /O</c> for every row regardless of
    /// medium or bus, which is what Windows' own Optimize Drives uses to pick the right operation itself.
    /// </summary>
    private static IReadOnlyList<CleanupTarget> DriveDefragTargets(Action<string>? logWarning) => BuildDriveDefragTargets(
        GatherDriveFacts(
            DriveInfo.GetDrives().Where(drive => drive.IsReady),
            drive =>
            {
                var letter = drive.Name.TrimEnd('\\');
                return new DriveFacts(
                    letter,
                    CleanupService.TryGetVolumeLabel(drive) ?? string.Empty,
                    drive.DriveType,
                    drive.TotalSize,
                    DriveMediaTypeReader.TryGetMediaType(letter, drive.TotalSize),
                    DriveMediaTypeReader.TryGetIsUsb(letter, drive.TotalSize));
            },
            logWarning));

    /// <summary>
    /// Runs <paramref name="extract"/> over every drive-like source, skipping (and reporting through
    /// <paramref name="logWarning"/>) any one that throws while its facts are read instead of faulting the
    /// whole catalogue: a drive can be pulled, or a share can turn restricted, at any point between the
    /// <see cref="DriveInfo.IsReady"/> check above and a property read such as <see cref="DriveInfo.TotalSize"/>.
    /// Generic over the source rather than <see cref="DriveInfo"/> directly, which is sealed and exposes no
    /// way to fabricate a throwing instance, so a test can prove the skip with a fake list instead.
    /// </summary>
    internal static IReadOnlyList<DriveFacts> GatherDriveFacts<TDrive>(
        IEnumerable<TDrive> drives, Func<TDrive, DriveFacts> extract, Action<string>? logWarning)
    {
        var facts = new List<DriveFacts>();

        foreach (var drive in drives)
        {
            try
            {
                facts.Add(extract(drive));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logWarning?.Invoke($"Cleanup: a drive could not be read for defrag targets, skipped: {ex.Message}");
            }
        }

        return facts;
    }

    /// <summary>All row logic lives here, pure over <see cref="DriveFacts"/>, so a test can drive every
    /// branch (SSD/HDD/Unspecified, USB/not, present/absent title and sub-line wording) without a real
    /// drive or a WMI call.</summary>
    internal static IReadOnlyList<CleanupTarget> BuildDriveDefragTargets(IEnumerable<DriveFacts> facts)
    {
        var targets = new List<CleanupTarget>();

        foreach (var f in facts)
        {
            var isEligibleDriveType = f.DriveType == DriveType.Fixed || (f.DriveType == DriveType.Removable && f.IsUsb);
            if (!isEligibleDriveType || f.MediaType == DriveMediaType.Unknown)
                continue;

            // Explorer style, the single title argument: "DataNeu (D:)" with a volume label, "D:\" without one.
            var displayName = string.IsNullOrEmpty(f.VolumeLabel) ? $"{f.Letter}\\" : $"{f.VolumeLabel} ({f.Letter})";

            var titleKey = f.MediaType switch
            {
                DriveMediaType.Hdd => "CleanupDefragRowHdd",
                DriveMediaType.Ssd => "CleanupDefragRowSsd",
                _ => "CleanupDefragRowUnspecified",
            };

            var mediaWordKey = f.MediaType switch
            {
                DriveMediaType.Hdd => "MediaTypeHdd",
                DriveMediaType.Ssd => "MediaTypeSsd",
                _ => "MediaTypeOtherDrive",
            };

            // Sub-line wording, exhaustively: USB with a known medium gets the
            // longer "bus, medium (dot) size" template with two words; USB alone or a known medium alone
            // gets the shorter "word (dot) size" template with one word.
            var (descriptionKey, wordKeys) = f.IsUsb
                ? f.MediaType is DriveMediaType.Hdd or DriveMediaType.Ssd
                    ? ("CleanupDriveSublineUsb", (IReadOnlyList<string>)["MediaTypeUsbDrive", mediaWordKey])
                    : ("CleanupDriveSubline", (IReadOnlyList<string>)["MediaTypeUsbDrive"])
                : ("CleanupDriveSubline", (IReadOnlyList<string>)[mediaWordKey]);

            targets.Add(new CleanupTarget(
                $"defrag-{f.Letter.TrimEnd(':')}", titleKey, descriptionKey, CleanupKind.Defragmentation,
                DefaultEnabled: false, RiskLevel: CleanupRiskLevel.Considered,
                ConsequenceKey: "CleanupDefragConsequence", NeedsElevation: true)
            {
                TitleArguments = [displayName],
                DriveLetter = f.Letter,
                MediaType = f.MediaType,
                DescriptionWordKeys = wordKeys,
                DescriptionBytes = f.TotalSize,
            });
        }

        return targets;
    }

    /// <summary>The shader caches that exist. <paramref name="localLow"/> null (the shell could not name the
    /// LocalLow folder) leaves its paths out rather than guessing them.</summary>
    internal static IReadOnlyList<string> ShaderCacheDirectories(string local, string? localLow)
    {
        var candidates = new List<string>
        {
            Path.Combine(local, "D3DSCache"),
            Path.Combine(local, "NVIDIA", "DXCache"),
            Path.Combine(local, "NVIDIA", "GLCache"),
            Path.Combine(local, "NVIDIA Corporation", "NV_Cache"),
            Path.Combine(local, "AMD", "DxCache"),
            Path.Combine(local, "AMD", "DxcCache"),
            Path.Combine(local, "AMD", "VkCache"),
            Path.Combine(local, "AMD", "GLCache"),
            Path.Combine(local, "Intel", "ShaderCache"),
        };

        if (localLow is not null)
        {
            candidates.Add(Path.Combine(localLow, "NVIDIA", "PerDriverVersion", "DXCache"));
            candidates.Add(Path.Combine(localLow, "NVIDIA", "PerDriverVersion", "GLCache"));
        }

        return Existing(candidates);
    }

    /// <summary>The package and build caches that exist. Not here on purpose: the package STORES (NuGet
    /// packages, node_modules, the pnpm content store, Yarn Berry zips, Cargo's unpacked sources), which are
    /// the installed packages themselves or break a build when half emptied.</summary>
    internal static IReadOnlyList<string> PackageCacheDirectories(string local, string profile, string temp) => Existing(
    [
        Path.Combine(local, "pip", "Cache"),
        Path.Combine(local, "npm-cache", "_cacache"),
        Path.Combine(local, "Yarn", "Cache"),
        Path.Combine(local, "NuGet", "v3-cache"),
        Path.Combine(local, "go-build"),
        Path.Combine(local, "pnpm-cache"),
        Path.Combine(local, "uv", "cache"),
        Path.Combine(profile, ".cargo", "registry", "cache"),
        Path.Combine(temp, "chocolatey"),
        Path.Combine(temp, "NuGetScratch"),
    ]);

    /// <summary>Folders inside the package caches that are not cache and stay: pnpm's dlx installs (linked
    /// into place and reused as a whole for a day, so a half-emptied one breaks the next run) and Go's fuzzing
    /// corpus, which <c>go clean -cache</c> keeps as well.</summary>
    internal static IReadOnlyList<string> PackageCacheKeptFolders(string local) => Distinct(
    [
        Path.Combine(local, "pnpm-cache", "dlx"),
        Path.Combine(local, "go-build", "fuzz"),
    ]);

    /// <summary>How long the cleanup waits for uv to clear its cache. Past it uv is not ended (a kill would leave
    /// half a cache): the cleanup stops waiting and counts the folder as not freed.</summary>
    internal static readonly TimeSpan UvCacheCleanTimeout = TimeSpan.FromMinutes(10);

    /// <summary>How long the cleanup waits for npm to clear its cache; past it npm is left to finish on its own.</summary>
    internal static readonly TimeSpan NpmCacheCleanTimeout = TimeSpan.FromMinutes(10);

    /// <summary>The uv and npm caches are emptied by their own tool, never file by file. A half-emptied uv entry
    /// would still be linked into new environments; npm keeps an index beside the content, and an index entry
    /// whose content file is gone makes every later npm call that reads it fail with ENOENT. The folder is passed
    /// explicitly so the tool cleans exactly the folder that was measured, whatever its own settings or
    /// environment say.</summary>
    internal static IReadOnlyDictionary<string, DirectoryCleanCommand> PackageCacheCleanCommands(string local, string profile)
    {
        var commands = new Dictionary<string, DirectoryCleanCommand>(StringComparer.OrdinalIgnoreCase);
        var uvCache = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(local, "uv", "cache")));
        if (Directory.Exists(uvCache))
        {
            commands[uvCache] = new DirectoryCleanCommand(
                "uv", Path.Combine(profile, ".local", "bin", "uv.exe"),
                ["cache", "clean", "--cache-dir", DirectoryCleanCommand.FolderToken, "--no-config", "--no-progress"],
                "uv cache clean", UvCacheCleanTimeout);
        }

        var npmCache = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(local, "npm-cache", "_cacache")));
        if (Directory.Exists(npmCache))
        {
            commands[npmCache] = new DirectoryCleanCommand(
                "npm", null,
                ["cache", "clean", "--force", "--cache", DirectoryCleanCommand.ParentFolderToken,
                 "--no-update-notifier", "--loglevel=error"],
                "npm cache clean", NpmCacheCleanTimeout);
        }

        return commands;
    }

    /// <summary>Like <see cref="Existing"/>, for single files: drops what is not there.</summary>
    private static IReadOnlyList<string> ExistingFiles(IEnumerable<string> paths) =>
        Distinct(paths).Where(File.Exists).ToList();

    /// <summary>
    /// Like <see cref="Distinct"/>, but drops what is not there. These targets name places that only exist
    /// when the tool that owns them is installed, and a row offering to clean a folder no machine has is
    /// noise: the list should describe THIS machine.
    /// </summary>
    private static IReadOnlyList<string> Existing(IEnumerable<string> paths) =>
        Distinct(paths).Where(Directory.Exists).ToList();

    private static IReadOnlyList<string> Distinct(IEnumerable<string> paths) =>
        paths.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Drops the user's own Temp from the candidates by folder identity, never by spelling: an 8.3 or
    /// differently cased path to the same folder must not slip through, because the elevated worker would
    /// then clean a folder the unelevated user can swap at will. Fail closed: an own Temp whose identity
    /// cannot be read yields nothing, and a candidate whose identity cannot be read is left out.
    /// More than one own Temp can exist: with TEMP redirected, <c>Path.GetTempPath()</c> and
    /// <c>%LOCALAPPDATA%\Temp</c> are two different folders, and both belong to the user.
    /// </summary>
    internal static IReadOnlyList<string> ExcludeOwnTemp(IEnumerable<string> candidates, params string[] ownTemps) =>
        ExcludeOwnTemp(candidates, ownTemps, null);

    /// <summary><paramref name="logWarning"/> hears about an own Temp whose identity cannot be read: that
    /// empties the whole list on purpose (fail closed), and the line says why.</summary>
    internal static IReadOnlyList<string> ExcludeOwnTemp(
        IEnumerable<string> candidates, IReadOnlyList<string> ownTemps, Action<string>? logWarning)
    {
        var own = new List<(uint VolumeSerial, ulong FileIndex)>();
        foreach (var ownTemp in ownTemps)
        {
            if (!CleanupSafety.TryReadDirectoryIdentity(ownTemp, out var identity))
            {
                logWarning?.Invoke(
                    $"Cleanup: the all-users Temp list is empty because an own Temp folder could not be read: {ownTemp}");
                return [];
            }

            own.Add(identity);
        }

        return candidates
            .Where(candidate => CleanupSafety.TryReadDirectoryIdentity(candidate, out var id) && !own.Contains(id))
            .ToList();
    }

    /// <summary>
    /// Every OTHER user's Temp folder: this user's own is already the first target. The profile folders come
    /// from the machine's profile list (a profile can live outside the Users folder); a test passes a users
    /// folder to list instead. Deleting inside another user's profile needs elevation; a folder that cannot
    /// be touched is simply skipped at run time.
    /// </summary>
    private static IReadOnlyList<string> OtherUsersTempDirectories(
        IReadOnlyList<string>? callerTempPaths, string? usersRootOverride, Action<string>? logWarning)
    {
        try
        {
            IReadOnlyList<string> profiles;
            if (usersRootOverride is not null)
            {
                if (!Directory.Exists(usersRootOverride))
                    return [];

                profiles = Directory.EnumerateDirectories(usersRootOverride).ToList();
            }
            else
            {
                profiles = ProfileFolders(ProfileListForTest.Value?.Invoke() ?? ReadProfileList());
            }

            // This process's own Temp folders plus the caller's: they differ whenever another account elevated.
            List<string> ownTemps =
            [
                Path.GetFullPath(Path.GetTempPath()),
                Path.GetFullPath(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp")),
            ];

            // A caller path is opened here with admin rights, so it must be a local, link-free folder: a share
            // would make the admin account sign in to it. One that is not leaves nothing to offer (fail closed).
            foreach (var callerTemp in callerTempPaths ?? [])
            {
                if (string.IsNullOrWhiteSpace(callerTemp))
                    continue;

                if (!CleanupSafety.IsLocalPathWithoutLinks(callerTemp))
                {
                    logWarning?.Invoke(
                        $"Cleanup: the all-users Temp list is empty because the caller's Temp is not a local folder: {callerTemp}");
                    return [];
                }

                ownTemps.Add(Path.GetFullPath(callerTemp));
            }

            return Distinct(ExcludeOwnTemp(profiles
                .Where(profile => IsUsableProfileFolder(profile, logWarning))
                .Select(profile => Path.Combine(profile, "AppData", "Local", "Temp"))
                .Where(CleanupSafety.IsLocalPathWithoutLinks)
                .Where(Directory.Exists),
                ownTemps, logWarning));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // an unreadable users directory (or a malformed caller path) simply means this target has nothing to offer
            return [];
        }
    }

    private static readonly Environment.SpecialFolder[] SystemFolders =
    [
        Environment.SpecialFolder.Windows,
        Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.CommonApplicationData,
    ];

    /// <summary>
    /// A profile path from the profile list is registry data, read and then walked with admin rights: its
    /// Temp folder is only offered when the profile is a local folder reached through no link (a network
    /// drive would make the admin account sign in to it), not a drive root and not inside Windows, Program
    /// Files or ProgramData. Checked before anything on that path is opened.
    /// </summary>
    internal static bool IsUsableProfileFolder(string profile, Action<string>? logWarning = null)
    {
        string? reason = null;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
            if (!CleanupSafety.IsLocalPathWithoutLinks(full))
                reason = "not a local folder or reached through a link";
            else if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full) ?? string.Empty), full, StringComparison.OrdinalIgnoreCase))
                reason = "a drive root";
            else if (SystemFolders
                     .Select(folder => Environment.GetFolderPath(folder))
                     .Where(folder => !string.IsNullOrEmpty(folder))
                     .Any(folder => IsUnder(full, Path.TrimEndingDirectorySeparator(folder))))
                reason = "inside a system folder";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "an unusable path";
        }

        if (reason is null)
            return true;

        logWarning?.Invoke($"Cleanup: the profile folder '{profile}' is left out of the all-users Temp list: {reason}.");
        return false;
    }

    private static bool IsUnder(string full, string ancestor) =>
        string.Equals(full, ancestor, StringComparison.OrdinalIgnoreCase)
        || full.StartsWith(ancestor + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Test seam for the machine's profile list (the registry read is not mockable otherwise): pairs
    /// of account SID and the raw profile path. Per async flow.</summary>
    internal static readonly AsyncLocal<Func<IReadOnlyList<KeyValuePair<string, string?>>>?> ProfileListForTest = new();

    private const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    private static IReadOnlyList<KeyValuePair<string, string?>> ReadProfileList()
    {
        try
        {
            using var list = Registry.LocalMachine.OpenSubKey(ProfileListKey);
            if (list is null)
                return [];

            var entries = new List<KeyValuePair<string, string?>>();
            foreach (var sid in list.GetSubKeyNames())
            {
                using var key = list.OpenSubKey(sid);
                var path = key?.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                entries.Add(new KeyValuePair<string, string?>(sid, path));
            }

            return entries;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// The profile folders of the real user accounts in a profile list: only local and domain accounts
    /// (SID prefix S-1-5-21-), never the system, service or app-pool profiles. A path may use
    /// %SystemDrive% or %SystemRoot%, read from the Windows folder, not from the environment (a variable the
    /// caller could have changed before an elevated process started); any other variable, a relative or
    /// network path leaves the entry out.
    /// </summary>
    internal static IReadOnlyList<string> ProfileFolders(IEnumerable<KeyValuePair<string, string?>> profileList)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var systemDrive = Path.GetPathRoot(windows)?.TrimEnd('\\') ?? "C:";
        var folders = new List<string>();

        foreach (var (sid, raw) in profileList)
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(raw))
                continue;

            var path = raw.Trim()
                .Replace("%SystemDrive%", systemDrive, StringComparison.OrdinalIgnoreCase)
                .Replace("%SystemRoot%", windows, StringComparison.OrdinalIgnoreCase);
            if (path.Contains('%') || path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
                continue;

            try
            {
                folders.Add(Path.GetFullPath(path));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        return folders;
    }
}
