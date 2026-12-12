using System.IO;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>One folder the leftover scan offers: not proven orphaned, only unexplained and long untouched.
/// The UI must show these individually and never pre-select one.</summary>
/// <param name="SizeBytes">The space the folder takes up on the drive, what cleaning it frees.</param>
/// <param name="LogicalBytes">The length of the content, shown beside the size when the two differ; 0 when not measured.</param>
public sealed record LeftoverCandidate(
    string Path, string DisplayName, long SizeBytes, DateTimeOffset NewestWriteTime, long LogicalBytes = 0);

/// <summary>
/// Finds folders of long-removed programs: direct children of %APPDATA%, %LOCALAPPDATA% (and its Programs
/// folder), ProgramData and both Program Files that no program on this machine explains and that nothing has
/// touched for <see cref="MinimumAge"/>. The decision is the opposite of "looks old": a folder is offered only
/// when EVERY source of evidence (see <see cref="LeftoverEvidence"/>) was read and none of it names the folder,
/// its owner or anything inside or around it. A source that cannot be read, a walk that cannot see the whole
/// folder, a name on the protected list: each means "not offered". The caller still shows every folder with
/// its size and last-used date and never preselects one.
/// </summary>
public static class AppDataLeftoverDiscovery
{
    /// <summary>Untouched for this long. Deliberately generous: a portable app someone still uses gets touched
    /// far more often than this, and the goal is to under-detect, never to over-detect.</summary>
    public static readonly TimeSpan MinimumAge = TimeSpan.FromDays(180);

    private const string ExplainedBy = "explained by ";
    private const string ExplainedByFolder = ExplainedBy + "folder ";
    private const int MaxFilesScannedPerCandidate = 2000;
    private const int MaxScanDepth = 3;

    /// <summary>
    /// Folder names that are never offered: Windows' own and shared runtime folders, graphics and game
    /// anti-cheat components, the places other programs keep shared state. Compared on the normalized name, as
    /// a whole or as the start of it ("Microsoft" also covers "MicrosoftEdge"). A name added here can only
    /// ever prevent an offer.
    /// </summary>
    private static readonly string[] ProtectedNames =
    [
        "Microsoft", "Windows", "Packages", "Temp", "Programs", "Package Cache", "Comms", "Publishers",
        "ConnectedDevices", "PlaceholderTileLogoFolder", "D3DSCache", "Low", "VirtualStore", "History",
        "Application Data", "Desktop", "Documents", "Templates", "Start Menu", "Common Files", "Default",
        "Public", "SoftwareDistribution", "USOShared", "USOPrivate", "regid.1991-06.com.microsoft",
        "ModifiableWindowsApps", "WindowsApps", "MSBuild", "dotnet", "NuGet", "Reference Assemblies",
        "WindowsPowerShell", "PowerShell", "PackageManagement", "InstallShield Installation Information",
        "Uninstall Information", "Internet Explorer", "Crypto", "SystemApps", "NVIDIA", "NVIDIA Corporation",
        "Intel", "AMD", "ATI", "Realtek", "Java", "Oracle", "Sun", "Python", "pip", "npm", "node", "NuGet",
        "Visual Studio", "VisualStudio", "Windows Kits", "WinGet", "regid", "cache", "logs", "ProgramData",
        "EasyAntiCheat", "Easy Anti-Cheat", "BattlEye", "Riot Vanguard", "Epic Online Services",
        "VulkanRT", "Vulkan SDK", "DIFX", "Adobe", "Apple", "Apple Computer", "Google", "Mozilla",
    ];

    private static readonly string[] ProtectedPrefixes =
    [
        "microsoft", "windows", "msbuild", "nvidia", "easyanticheat", "battleye", "vanguard", "dotnet",
        "visualstudio", "package", "ultimateupdater", "windowsupdater", "mozilla", "vulkan",
    ];

    /// <summary>One top-level folder and what was decided about it: <see cref="Reason"/> is null for an offer.</summary>
    internal sealed record Verdict(string Path, string? Reason, DateTimeOffset NewestWriteTime);

    /// <summary>The folders to offer. Empty when any evidence could not be read.</summary>
    public static IReadOnlyList<LeftoverCandidate> DiscoverCandidates(DateTimeOffset now, CancellationToken cancellationToken = default) =>
        Discover(now, cancellationToken, timing: null);

    /// <summary><see cref="DiscoverCandidates(DateTimeOffset, CancellationToken)"/> that also writes what it decided
    /// into <paramref name="logging"/>: a summary line, and in a Debug build one line per judged folder with the reason.</summary>
    public static IReadOnlyList<LeftoverCandidate> DiscoverCandidates(
        DateTimeOffset now, LoggingService? logging, CancellationToken cancellationToken = default) =>
        Discover(now, cancellationToken, timing: null, logging);

    /// <summary><see cref="DiscoverCandidates(DateTimeOffset, CancellationToken)"/> with the time of each phase collected into <paramref name="timing"/>.</summary>
    internal static IReadOnlyList<LeftoverCandidate> Discover(
        DateTimeOffset now, CancellationToken cancellationToken, ScanPhaseTimes? timing, LoggingService? logging = null)
    {
        var roots = LeftoverRoots.Current();
        var evidence = LeftoverEvidenceReader.Read(roots, cancellationToken, timing);
        if (evidence is null)
        {
            logging?.EventFailed("clean", "Leftover scan: a source of evidence could not be read in full, nothing is offered");
            return [];
        }

        var verdicts = Judge(roots, evidence, now, cancellationToken, timing);
        LogVerdicts(logging, verdicts);
        var offers = ScanPhaseTimes.Run(timing, "sizes of the offers", () => Offers(verdicts, cancellationToken));
        logging?.Event("clean", $"Leftover scan: {verdicts.Count} folders judged, {offers.Count} offered");
        return offers;
    }

    /// <summary>One line per judged folder (its name only) with the reason it was not offered. Debug builds only: a
    /// release log would list the folder names of the user's profile on every scan.</summary>
    [System.Diagnostics.Conditional("DEBUG")]
    internal static void LogVerdicts(LoggingService? logging, IEnumerable<Verdict> verdicts)
    {
        if (logging is null)
            return;

        foreach (var verdict in verdicts)
        {
            // "explained by folder <path>" is cut to the claimed folder's name: no path goes into the log.
            var reason = verdict.Reason is { } text && text.StartsWith(ExplainedByFolder, StringComparison.Ordinal)
                ? ExplainedByFolder + Path.GetFileName(text[ExplainedByFolder.Length..])
                : verdict.Reason;
            logging.Event("clean", $"Leftover judged: {Path.GetFileName(verdict.Path)}: "
                + (reason is null ? "offered" : "not offered, " + reason));
        }
    }

    /// <summary>The offers of a judged list, each with its size.</summary>
    internal static IReadOnlyList<LeftoverCandidate> Offers(IEnumerable<Verdict> verdicts, CancellationToken cancellationToken) =>
        [.. verdicts.Where(v => v.Reason is null).Select(v =>
        {
            var size = DirectorySizeWalker.MeasureDetailed(v.Path, MaxScanDepth, MaxFilesScannedPerCandidate, cancellationToken);
            return new LeftoverCandidate(
                v.Path, Path.GetFileName(v.Path), size.Allocated, v.NewestWriteTime, size.Logical);
        })];

    /// <summary>Every direct child of the scanned roots with its verdict. The seam a test or a read-only
    /// comparison run drives with a hand-built machine.</summary>
    internal static IReadOnlyList<Verdict> Judge(
        LeftoverRoots roots, LeftoverEvidence evidence, DateTimeOffset now, CancellationToken cancellationToken,
        ScanPhaseTimes? timing = null)
    {
        var verdicts = new List<Verdict>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots.InstallRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root))
                continue;

            foreach (var folder in SafeEnumerate.Directories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var full = LeftoverRoots.Full(folder);
                if (full is null || !seen.Add(full))
                    continue;

                verdicts.Add(JudgeFolder(full, roots, evidence, now, cancellationToken, timing));
            }
        }

        return verdicts;
    }

    private static Verdict JudgeFolder(
        string full, LeftoverRoots roots, LeftoverEvidence evidence, DateTimeOffset now, CancellationToken cancellationToken,
        ScanPhaseTimes? timing = null)
    {
        Verdict No(string reason, DateTimeOffset? newest = null) => new(full, reason, newest ?? DateTimeOffset.MaxValue);

        // The scanned roots themselves and the other root's folders ("Programs" below Local, say) are never
        // candidates; a folder that holds one of them is not either.
        if (roots.InstallRoots.Any(root => LeftoverRoots.SamePath(full, root) || LeftoverRoots.IsBelow(root, full)))
            return No("a scanned root");

        var name = Path.GetFileName(full);
        var normalized = LeftoverNames.Normalize(name);
        if (normalized.Length == 0 || name.StartsWith('.') || name.StartsWith('{') || name.StartsWith('$') || name.StartsWith('~'))
            return No("unusual name");

        if (IsProtectedName(normalized))
            return No("protected name");

        if (!LeftoverTargetSafety.IsSafeFolder(full, roots, out var safety))
            return No("unsafe: " + safety);

        if (IsSystemOrOffline(full))
            return No("system or offline folder");

        var explanation = ScanPhaseTimes.Run(timing, "judge: evidence match", () => evidence.Explain(full, roots));
        if (explanation is not null)
            return No(ExplainedBy + explanation);

        var newest = ScanPhaseTimes.Run(timing, "judge: newest write time walk", () => NewestWriteTime(full, cancellationToken, now - MinimumAge));
        if (now - newest < MinimumAge)
            return No("touched within the minimum age", newest);

        switch (ScanPhaseTimes.Run(timing, "judge: recent use walk", () => UseOf(full, now, cancellationToken)))
        {
            case FolderUse.Recent:
                return No("a file in it was created, written or opened recently", newest);
            case FolderUse.Unknown:
                return No("not fully readable", newest);
            case FolderUse.Empty:
                return No("empty", newest);
        }

        return new Verdict(full, null, newest);
    }

    internal static bool IsProtectedName(string normalized) =>
        ProtectedNames.Any(p => LeftoverNames.Normalize(p) == normalized)
        || ProtectedPrefixes.Any(p => normalized.StartsWith(p, StringComparison.Ordinal))
        || LeftoverNames.IsGeneric(normalized);

    /// <summary>A system, offline (cloud-only) or device folder is never offered. Hidden alone does not exclude:
    /// app data folders are often hidden and the evidence rules judge them like any other.</summary>
    private static bool IsSystemOrOffline(string folder)
    {
        try
        {
            return (File.GetAttributes(folder) & (FileAttributes.System | FileAttributes.Offline | FileAttributes.Device)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// What a full walk of a folder says about its use: Recent when any file in it was created, written or
    /// opened within the minimum age (a program that still reads its data, a copy made lately, a portable
    /// program that is only ever run), Unknown when the walk could not see the whole folder, Empty when it
    /// holds no file at all (nothing to free, nothing that shows a program lived there), otherwise Idle.
    /// Last-access times are only as good as the file system keeps them, and a scanner that reads every file
    /// refreshes them: both can only hide a folder, never offer one.
    /// </summary>
    internal static FolderUse UseOf(string folder, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var scanned = 0;
        var incomplete = false;
        var recent = false;

        void Walk(string dir, int depth)
        {
            if (recent || incomplete)
                return;

            if (depth > MaxScanDepth)
            {
                incomplete = true;
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            // The first recent file settles the verdict: the rest of the folder is not read. The times are read
            // from the file itself, not the directory listing: a listing entry can lag behind for a hard-linked
            // file, and a stale old time here would offer a folder that is in use.
            foreach (var file in SafeEnumerate.Files(dir, () => incomplete = true))
            {
                if (scanned++ >= MaxFilesScannedPerCandidate)
                {
                    incomplete = true;
                    return;
                }

                try
                {
                    // One FileInfo caches its attribute read: one call for all three times, not three.
                    var info = new FileInfo(file);
                    var newest = info.CreationTimeUtc;
                    if (info.LastWriteTimeUtc > newest)
                        newest = info.LastWriteTimeUtc;
                    if (info.LastAccessTimeUtc > newest)
                        newest = info.LastAccessTimeUtc;

                    if (now - new DateTimeOffset(newest, TimeSpan.Zero) < MinimumAge)
                    {
                        recent = true;
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    incomplete = true;
                }
            }

            foreach (var sub in SafeEnumerate.Directories(dir, () => incomplete = true))
            {
                Walk(sub, depth + 1);
                if (recent || incomplete)
                    return;
            }
        }

        Walk(folder, 0);
        if (recent)
            return FolderUse.Recent;

        if (incomplete)
            return FolderUse.Unknown;

        return scanned == 0 ? FolderUse.Empty : FolderUse.Idle;
    }

    /// <summary>The most recent write time of anything found within the scan bound, the folder's own
    /// timestamp counts too, so an empty folder is judged by when it was last touched, not treated as
    /// infinitely old.</summary>
    internal static DateTimeOffset NewestWriteTime(string directory, CancellationToken cancellationToken) =>
        NewestWriteTime(directory, cancellationToken, stopAfter: null);

    /// <summary>As above, and the walk ends at the first write time later than <paramref name="stopAfter"/>: the
    /// caller only asks whether anything is that recent, so the rest of a folder in use is never read. The
    /// value returned then is that write time, not the newest one.</summary>
    internal static DateTimeOffset NewestWriteTime(string directory, CancellationToken cancellationToken, DateTimeOffset? stopAfter)
    {
        // Anything that stops the walk from seeing a folder in full means "recent" (MaxValue), so the
        // folder is never offered: a partial listing could hide the file that proves it is in use.
        DateTimeOffset newest;
        try
        {
            if (!Directory.Exists(directory))
                return DateTimeOffset.MaxValue; // gone since it was listed; nothing to judge

            newest = new DateTimeOffset(Directory.GetLastWriteTimeUtc(directory), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTimeOffset.MaxValue;
        }

        if (stopAfter is { } early && newest > early)
            return newest;

        var scanned = 0;
        var listingFailed = false;
        var found = false;
        // Hitting the file cap or the depth limit is a partial view too: the newest file may be exactly the
        // part that was not looked at, so it counts like a failed listing.
        var truncated = false;
        void OnListingError() => listingFailed = true;

        void Walk(string dir, int depth)
        {
            if (found)
                return;

            if (depth > MaxScanDepth || scanned >= MaxFilesScannedPerCandidate)
            {
                truncated = true;
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            foreach (var file in SafeEnumerate.Files(dir, OnListingError))
            {
                if (scanned++ >= MaxFilesScannedPerCandidate)
                {
                    truncated = true;
                    return;
                }

                try
                {
                    var written = File.GetLastWriteTimeUtc(file);
                    if (written > newest.UtcDateTime)
                        newest = new DateTimeOffset(written, TimeSpan.Zero);

                    if (stopAfter is { } limit && newest > limit)
                    {
                        found = true;
                        return;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best-effort housekeeping only.
                }
            }

            foreach (var sub in SafeEnumerate.Directories(dir, OnListingError))
            {
                if (scanned >= MaxFilesScannedPerCandidate)
                {
                    truncated = true;
                    return;
                }

                Walk(sub, depth + 1);
                if (found)
                    return;
            }
        }

        Walk(directory, 0);
        return found ? newest : listingFailed || truncated ? DateTimeOffset.MaxValue : newest;
    }

    internal enum FolderUse
    {
        Idle,
        Recent,
        Unknown,
        Empty,
    }
}
