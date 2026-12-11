using System.IO;
using Microsoft.Win32;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>The fixed catalogue, in the order the dialog shows it.</summary>
public static partial class CleanupCatalog
{
    /// <summary>
    /// Each target carries its own <c>DefaultEnabled</c>: the routine temp and cache folders are on, the
    /// riskier or opt-in ones (recycle bin, driver and Python version cleanup, most repair steps, some
    /// folders) are off. Nothing here is ever run automatically: a cleanup always requires the user
    /// to press the button and then confirm the red warning. <paramref name="logWarning"/> hears about any
    /// drive skipped while gathering the defrag targets below (optional: every other caller of this method
    /// still works with none).
    /// </summary>
    public static IReadOnlyList<CleanupTarget> Build(
        Action<string>? logWarning = null, IReadOnlyDictionary<string, int>? minFileAgeHours = null) =>
        BuildFor(logWarning, null, minFileAgeHours: minFileAgeHours);

    /// <summary>This process's own Temp folders: the redirected <c>%TEMP%</c> and the one under the local
    /// profile. The unelevated app sends them to the elevated worker (see <see cref="CleanupCommand.CallerTempPaths"/>).</summary>
    internal static IReadOnlyList<string> OwnTempPaths() =>
        Distinct([
            Path.GetTempPath(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"),
        ]);

    /// <summary>
    /// The catalogue as the elevated worker builds it. <paramref name="callerTempPaths"/> are the
    /// unelevated caller's own Temp folders as the caller reported them: with over-the-shoulder elevation the
    /// worker runs as ANOTHER account, so its own Temp is not the signed-in user's, and without them that user's
    /// Temp would be listed (and cleaned with admin rights) as an "other user's" Temp. The paths are only ever
    /// used to take folders OUT of the all-users Temp list, never to add or delete anything, so a hostile value
    /// can only shrink it. <paramref name="usersRoot"/> is a test seam for the profiles folder.
    /// <paramref name="minFileAgeHours"/> are the user's own "only files older than" ages (target id to hours); each
    /// is clamped to its row's bounds here, which also keeps a value from the pipe inside them.
    /// </summary>
    internal static IReadOnlyList<CleanupTarget> BuildFor(
        Action<string>? logWarning, IReadOnlyList<string>? callerTempPaths, string? usersRoot = null, bool ownData = true,
        IReadOnlyDictionary<string, int>? minFileAgeHours = null) =>
        CleanupMinFileAge.ApplyAll(
            WithDisjointPaths(BuildCatalog(logWarning, callerTempPaths, usersRoot, ownData)), minFileAgeHours);

    /// <summary>How old a file in a temp location must be before cleanup takes it: a day, so an installer
    /// that is between two steps, a download in progress or another signed-in user's live files stay.</summary>
    internal static readonly TimeSpan TempMinFileAge = TimeSpan.FromHours(24);

    /// <summary>The same for a cache folder, which programs rewrite constantly and rebuild on demand: an hour
    /// is enough to leave what is being written right now.</summary>
    internal static readonly TimeSpan CacheMinFileAge = TimeSpan.FromHours(1);

    private static IReadOnlyList<CleanupTarget> BuildCatalog(
        Action<string>? logWarning, IReadOnlyList<string>? callerTempPaths, string? usersRoot, bool ownData)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var sfc = Path.Combine(system, "sfc.exe");
        var dism = Path.Combine(system, "Dism.exe");

        return
        [
            new CleanupTarget("user-temp", "CleanupUserTemp", "CleanupUserTempDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupUserTempConsequence")
            {
                MinFileAge = TempMinFileAge,
                // The same list the caller reports to the worker, so the row and the worker's skip list cannot drift.
                Directories = OwnTempPaths(),
            },

            new CleanupTarget("all-users-temp", "CleanupAllUsersTemp", "CleanupAllUsersTempDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupAllUsersTempConsequence", NeedsElevation: true)
            {
                MinFileAge = TempMinFileAge,
                Directories = OtherUsersTempDirectories(callerTempPaths, usersRoot, logWarning),
            },

            new CleanupTarget("windows-temp", "CleanupWindowsTemp", "CleanupWindowsTempDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupWindowsTempConsequence", NeedsElevation: true)
            {
                MinFileAge = TempMinFileAge,
                Directories = Distinct([Path.Combine(windows, "Temp")]),
            },

            new CleanupTarget("windows-update-cache", "CleanupUpdateCache", "CleanupUpdateCacheDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupUpdateCacheConsequence", NeedsElevation: true)
            {
                MinFileAge = TempMinFileAge,
                AdminOnlyDelete = true,
                Directories = Distinct([Path.Combine(windows, "SoftwareDistribution", "Download")]),
            },

            new CleanupTarget("thumbnail-cache", "CleanupThumbnails", "CleanupThumbnailsDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupThumbnailsConsequence")
            {
                MinFileAge = CacheMinFileAge,
                Directories = Distinct([Path.Combine(local, "Microsoft", "Windows", "Explorer")]),
            },

            new CleanupTarget("crash-dumps", "CleanupCrashDumps", "CleanupCrashDumpsDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupCrashDumpsConsequence")
            {
                MinFileAge = CacheMinFileAge,
                Directories = Distinct([Path.Combine(local, "CrashDumps")]),
            },

            // Shader caches. Every one of these is rebuilt by the driver on demand; the only cost of
            // emptying them is a slightly longer first launch of whatever used them. Nothing here belongs to a
            // browser: those rows are built separately, per installed browser, and never by a folder name.
            new CleanupTarget("shader-cache", "CleanupShaderCache", "CleanupShaderCacheDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupShaderCacheConsequence")
            {
                MinFileAge = CacheMinFileAge,
                Directories = ShaderCacheDirectories(local, KnownFolderPaths.LocalAppDataLow()),
            },

            // What package managers keep so a reinstall need not download again. Safe to drop: every one of
            // them re-fetches on demand. The package STORES (.nuget\packages, node_modules) are not here:
            // those are the installed packages themselves, not a cache.
            new CleanupTarget("package-manager-cache", "CleanupPackageCache", "CleanupPackageCacheDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupPackageCacheConsequence")
            {
                MinFileAge = CacheMinFileAge,
                Directories = PackageCacheDirectories(local, profile, Path.GetTempPath()),
                CleanCommands = PackageCacheCleanCommands(local, profile),
                ExcludedDirectories = PackageCacheKeptFolders(local),
            },

            // Build-tool caches. Gradle's build cache and the Android SDK's download cache are both
            // regenerated; neither holds a project or a setting.
            new CleanupTarget("build-tool-cache", "CleanupBuildCache", "CleanupBuildCacheDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupBuildCacheConsequence")
            {
                MinFileAge = CacheMinFileAge,
                Directories = Existing(
                [
                    Path.Combine(profile, ".gradle", "caches", "build-cache-1"),
                    Path.Combine(profile, ".android", "cache"),
                ]),
            },

            // Every OTHER program's cache/log folder this catalogue does not already name individually,
            // found by walking %LOCALAPPDATA%/%APPDATA%/%PROGRAMDATA% rather than by listing programs;
            // see AppCacheDiscovery. OFF by default: broader and less individually reviewed than the rest
            // of this table, even though the same safety gate applies.
            new CleanupTarget("app-cache-sweep", "CleanupAppCacheSweep", "CleanupAppCacheSweepDesc",
                CleanupKind.AppCacheSweep, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupAppCacheSweepConsequence")
            {
                MinFileAge = CacheMinFileAge,
            },

            // Whole folders of programs that are gone, found by AppDataLeftoverDiscovery: only folders no
            // evidence on this machine explains and nothing has touched for months. OFF and never
            // pre-selected, every folder is its own row the user ticks, and a pick moves into the 14-day quarantine.
            new CleanupTarget("leftover-programs", "CleanupLeftoverInstalls", "CleanupLeftoverInstallsDesc",
                CleanupKind.LeftoverInstalls, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "CleanupLeftoverInstallsConsequence"),

            // Folders pip itself leaves behind under a "~"-prefixed name after an install got interrupted
            // mid-rename; unambiguous by construction, see PythonCleanupDiscovery, so this is safe and on
            // by default, unlike the app-cache sweep above.
            new CleanupTarget("pip-install-leftovers", "CleanupPipLeftovers", "CleanupPipLeftoversDesc",
                CleanupKind.PipInstallLeftovers, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupPipLeftoversConsequence"),

            // Kernel crash dumps. Each is hundreds of megabytes and only useful while someone is actually
            // investigating a blue screen: which is why this one is OFF unless asked for.
            new CleanupTarget("memory-dumps", "CleanupMemoryDumps", "CleanupMemoryDumpsDesc",
                CleanupKind.Directories, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupMemoryDumpsConsequence", NeedsElevation: true)
            {
                // The full dump is one file in the Windows folder, which only an administrator may delete: an
                // unelevated run skips the row as needs-admin instead of reading "done" with nothing freed.
                MinFileAge = CacheMinFileAge,
                AdminOnlyDelete = true,
                Directories = Existing([Path.Combine(windows, "Minidump"), Path.Combine(windows, "LiveKernelReports")]),
                Files = ExistingFiles([Path.Combine(windows, "MEMORY.DMP")]),
            },

            // Windows' own logs (CBS, DISM, setup). Safe to delete (Windows recreates them) but they are
            // exactly what someone diagnosing a failed update would want, so this is OFF by default.
            new CleanupTarget("windows-logs", "CleanupWindowsLogs", "CleanupWindowsLogsDesc",
                CleanupKind.Directories, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupWindowsLogsConsequence", NeedsElevation: true)
            {
                Directories = Existing([Path.Combine(windows, "Logs")]),
            },

            // Off by default: emptying the bin is the one target whose contents the user may still want.
            new CleanupTarget("recycle-bin", "CleanupRecycleBin", "CleanupRecycleBinDesc",
                CleanupKind.RecycleBin, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupRecycleBinConsequence"),

            // Needs admin to write its unattended profile; without it the run is skipped entirely, so it
            // is flagged like every other elevation target rather than failing quietly.
            new CleanupTarget("disk-cleanup", "CleanupDiskCleanup", "CleanupDiskCleanupDesc",
                CleanupKind.DiskCleanup, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupDiskCleanupConsequence", NeedsElevation: true)
            {
                DiskCleanupHandlers = CleanupService.SafeVolumeCaches,
            },

            // The folder a feature update leaves for "go back". Removed only through Windows' own handler
            // (profile 4712 with that handler alone), never by deleting the folder ourselves. Off by default and
            // red: afterwards the way back to the previous Windows version is gone.
            new CleanupTarget("windows-old", "CleanupWindowsOld", "CleanupWindowsOldDesc",
                CleanupKind.DiskCleanup, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "CleanupWindowsOldConsequence", NeedsElevation: true)
            {
                DiskCleanupHandlers = [CleanupTarget.PreviousInstallationsHandler],
            },

            // DISM comes FIRST, sfc restores from the component store DISM repairs. They are two separately
            // selectable rows, and catalogue order is run order. Both start OFF: they free no space and take a
            // long time, so they are an opt-in, not part of every run.
            new CleanupTarget("system-repair-dism", "CleanupSystemRepairDism", "CleanupSystemRepairDismDesc",
                CleanupKind.SystemRepair, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupSystemRepairDismConsequence", NeedsElevation: true)
            {
                RepairSteps =
                [
                    new RepairStep(dism, ["/Online", "/Cleanup-Image", "/CheckHealth"], "DISM /CheckHealth"),
                    new RepairStep(dism, ["/Online", "/Cleanup-Image", "/ScanHealth"], "DISM /ScanHealth"),
                    new RepairStep(dism, ["/Online", "/Cleanup-Image", "/RestoreHealth"], "DISM /RestoreHealth"),
                ],
            },

            new CleanupTarget("system-repair-sfc", "CleanupSystemRepairSfc", "CleanupSystemRepairSfcDesc",
                CleanupKind.SystemRepair, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupSystemRepairSfcConsequence", NeedsElevation: true)
            {
                RepairSteps = [new RepairStep(sfc, ["/scannow"], "sfc /scannow")],
            },

            // Component-store cleanup, after the repair rows, same catalogue-order-is-run-order
            // rule. ResetBase supersedes the plain cleanup when both are selected
            // (CleanupViewModel.Run.RunCleanupAsync drops the plain row from that run). Off by default:
            // the Standard profile has no component-store row (CleanupProfileRules), so "default" and
            // Standard are one and the same set.
            new CleanupTarget(
                "component-cleanup", "CleanupComponentCleanup", "CleanupComponentCleanupDesc",
                CleanupKind.SystemRepair, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupComponentCleanupConsequence", NeedsElevation: true)
            {
                RepairSteps =
                [
                    new RepairStep(
                        dism, ["/Online", "/Cleanup-Image", "/StartComponentCleanup"], "DISM /StartComponentCleanup"),
                ],
            },

            new CleanupTarget(
                "component-resetbase", "CleanupComponentResetBase", "CleanupComponentResetBaseDesc",
                CleanupKind.SystemRepair, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "CleanupComponentResetBaseConsequence", NeedsElevation: true)
            {
                RepairSteps =
                [
                    new RepairStep(
                        dism, ["/Online", "/Cleanup-Image", "/StartComponentCleanup", "/ResetBase"],
                        "DISM /StartComponentCleanup /ResetBase"),
                ],
            },

            .. RegistryCleanupCatalog.Build(),

            // The unpacked setup files a graphics or chipset driver installer leaves in C:\NVIDIA, C:\AMD and
            // C:\Intel. Not a temp or cache name, so CleanupSafety.IsSafeToEmpty refuses them; the target
            // is gated by the exact allow-list CleanupSafety.IsDriverInstallerLeftover instead (scan, clean and
            // the elevated worker all ask it). The installed driver is not in these folders.
            new CleanupTarget("driver-installer-leftovers", "CleanupDriverInstallerLeftovers", "CleanupDriverInstallerLeftoversDesc",
                CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupDriverInstallerLeftoversConsequence", NeedsElevation: true)
            {
                MinFileAge = TempMinFileAge,
                DriverInstallerFolders = true,
                Directories = Distinct(CleanupSafety.FindDriverInstallerLeftovers()),
            },

            // Security-critical: the elevated worker removes a device and deletes a driver package.
            // Off by default and red risk like the registry rows above; every row is individually
            // selectable and none is pre-selected (see DriverCleanupDiscovery/DriverCleanupExecutor).
            new CleanupTarget("driver-cleanup", "CleanupDrivers", "CleanupDriversDesc",
                CleanupKind.DriverCleanup, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "CleanupDriversConsequence", NeedsElevation: true),

            // Security-critical the same way the driver row above is: the elevated worker runs an
            // interpreter's own registered uninstaller, but only for a machine-wide one. A per-user
            // interpreter's uninstall entry lives under HKCU, which the same unprivileged user this app
            // already runs as could tamper with, so PythonVersionCleanupExecutor never lets the elevated
            // worker touch a per-user row at all; the ordinary unelevated app removes those itself. This
            // target's own NeedsElevation stays true because the model has one flag per target and a
            // machine-wide selection genuinely needs it; a purely per-user selection just makes the
            // elevated call above a no-op.
            new CleanupTarget("old-python-versions", "CleanupOldPythonVersions", "CleanupOldPythonVersionsDesc",
                CleanupKind.OldPythonVersions, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "CleanupOldPythonVersionsConsequence", NeedsElevation: true),

            // The setup of each superseded SDK or runtime removes itself through the uninstaller's own runner, which asks
            // for administrator rights per machine-wide setup; the row itself runs unelevated and ticks nothing by default.
            new CleanupTarget("old-dotnet-versions", "CleanupOldDotnet", "CleanupOldDotnetDesc",
                CleanupKind.OldDotnetVersions, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupOldDotnetConsequence"),

            // Keeps only the newest restore point. Off by default: the older points are the way back to an earlier state.
            new CleanupTarget("old-restore-points", "CleanupRestorePoints", "CleanupRestorePointsDesc",
                CleanupKind.RestorePoints, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupRestorePointsConsequence", NeedsElevation: true),

            // An info row: the size of hiberfil.sys and one switch. Reading needs no rights, so the row is not marked as
            // needing admin; only the button's click starts the elevated worker. Never ticked, never part of a total.
            new CleanupTarget("hibernation", "CleanupHibernation", "CleanupHibernationDesc",
                CleanupKind.HibernationInfo, DefaultEnabled: false,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupHibernationConsequence"),

            .. DeveloperTargets(profile),
            .. (ownData ? OwnDataTargets() : []),
            .. LauncherTargets(logWarning),
            .. BrowserTargets(),

            .. DriveDefragTargets(logWarning),
        ];
    }

}
