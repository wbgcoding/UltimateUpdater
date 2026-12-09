using System.IO;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.Cleanup;

public static partial class CleanupCatalog
{
    /// <summary>How old the app's zipped day logs must be before they are offered.</summary>
    internal static readonly TimeSpan OwnLogMinAge = TimeSpan.FromDays(30);

    /// <summary>How old a crash dump of the app must be before it is offered: a week is enough to have looked at it.</summary>
    internal static readonly TimeSpan OwnCrashDumpMinAge = TimeSpan.FromDays(7);

    /// <summary>How old a registry or driver backup must be before it is offered: the way back to an earlier cleanup.</summary>
    internal static readonly TimeSpan OwnBackupMinAge = TimeSpan.FromDays(90);

    /// <summary>
    /// The five rows for this app's own data, one target each because the age, the default and the risk are per
    /// target. They are built in the app's own process only: the elevated worker never resolves where the data
    /// lives (that would run the whole <c>AppPaths</c> initializer as admin), and none of these rows needs it.
    /// </summary>
    private static IReadOnlyList<CleanupTarget> OwnDataTargets()
    {
        var roots = CleanupSafety.OwnDataRootsForTest.Value ?? ResolveOwnDataRoots();
        return roots is null ? [] : OwnDataTargets(roots);
    }

    /// <summary>How often this thread resolved the own-data roots from <c>AppPaths</c> (test probe: the service must never).</summary>
    [ThreadStatic]
    internal static int OwnDataResolveCount;

    private static CleanupSafety.OwnDataRoots? ResolveOwnDataRoots()
    {
        if (ElevationService.IsElevatedWorkerProcess)
            return null;

        OwnDataResolveCount++;

        var roots = CleanupSafety.OwnDataRoots.TryCreate(
            AppPaths.LocalDirectory, AppPaths.DataDirectory, RegistryCleanupSettings.DefaultBackupFolder);
        if (roots is not null)
            CleanupSafety.RegisterOwnDataRoots(roots);

        return roots;
    }

    internal static IReadOnlyList<CleanupTarget> OwnDataTargets(CleanupSafety.OwnDataRoots roots) =>
    [
        new("app-own-logs", "CleanupOwnLogs", "CleanupAppOwnDataDesc",
            CleanupKind.Directories, DefaultEnabled: true,
            RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupAppOwnDataConsequence")
        {
            MinFileAge = OwnLogMinAge,
            Directories = Existing([roots.LogArchiveFolder]),
        },

        // The dumps are named one by one: a pattern is not a target field, and the logs folder also holds today's log.
        new("app-own-crash-dumps", "CleanupOwnCrashDumps", "CleanupAppOwnDataDesc",
            CleanupKind.Directories, DefaultEnabled: true,
            RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupAppOwnDataConsequence")
        {
            MinFileAge = OwnCrashDumpMinAge,
            Files = OwnCrashDumps(roots.LogsFolder),
        },

        new("app-own-icon-cache", "CleanupOwnIconCache", "CleanupAppOwnDataDesc",
            CleanupKind.Directories, DefaultEnabled: true,
            RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "CleanupAppOwnDataConsequence")
        {
            Directories = Existing([roots.IconCacheFolder]),
        },

        // The next two are the way back from an earlier registry or driver cleanup: offered, never ticked.
        new("app-own-registry-backups", "CleanupOwnRegistryBackups", "CleanupAppOwnDataDesc",
            CleanupKind.Directories, DefaultEnabled: false,
            RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupAppOwnDataBackupsConsequence")
        {
            MinFileAge = OwnBackupMinAge,
            Directories = Existing([roots.RegistryBackupFolder]),
        },

        new("app-own-driver-backups", "CleanupOwnDriverBackups", "CleanupAppOwnDataDesc",
            CleanupKind.Directories, DefaultEnabled: false,
            RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "CleanupAppOwnDataBackupsConsequence")
        {
            MinFileAge = OwnBackupMinAge,
            Directories = Existing([roots.DriverBackupFolder]),
        },
    ];

    /// <summary>The app's crash dumps directly in the logs folder, newest or not (the row's age rule decides).</summary>
    private static IReadOnlyList<string> OwnCrashDumps(string logsFolder)
    {
        try
        {
            return Directory.Exists(logsFolder)
                ? Distinct(Directory.EnumerateFiles(logsFolder, CrashDumpWriter.Prefix + "*" + CrashDumpWriter.Extension))
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
