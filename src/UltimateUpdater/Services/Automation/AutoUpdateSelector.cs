using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// One update row as the automatic run sees it: plain values, so the filter stays a pure function.
/// <paramref name="ExecutablePaths"/> holds the names of the running programs that would hold the row's files
/// (what <c>InstallBlockers.Detect</c> found; empty when nothing blocks it), the very probe the install path uses.
/// </summary>
public sealed record AutoUpdateCandidate(
    string Key,
    string Name,
    string SourceId,
    SourceTier Tier,
    bool CanInstall,
    bool IsManualOnly,
    bool IsCritical,
    bool IsIgnored,
    bool IsSnoozed,
    bool NeedsAdmin,
    bool IsOwnApp,
    IReadOnlyList<string> ExecutablePaths,
    bool InstallsWholeSource = false);

/// <summary>What the filters made of the rows: what installs, what waits for the admin decision, what was left out.</summary>
public sealed record AutoUpdateSelection(
    IReadOnlyList<AutoUpdateCandidate> Install,
    IReadOnlyList<AutoUpdateCandidate> AdminRows,
    IReadOnlyList<AutoUpdateCandidate> SkippedRunning,
    IReadOnlyList<AutoUpdateCandidate> SkippedOther)
{
    public static AutoUpdateSelection Empty { get; } = new([], [], [], []);
}

/// <summary>
/// Decides which updates an automatic run takes, after the user's filters. Nothing here installs or asks:
/// the runner decides what happens to <see cref="AutoUpdateSelection.AdminRows"/> (service route or the
/// "admin parts skipped" window). Ignored and snoozed rows, manual-only and launcher rows and the app's own row
/// never get in, whatever the settings say.
/// </summary>
public static class AutoUpdateSelector
{
    private const string OwnAppName = "Ultimate Updater";
    private const string OldAppName = "Windows Updater";

    /// <summary>The installer's AppId: the registry uninstall entry and some package ids carry it.</summary>
    private const string OwnInstallerId = "8C4F2A91-3B7D-4E5A-9C21-6D8E4F1B2A73";

    public static AutoUpdateSelection Select(
        IEnumerable<AutoUpdateCandidate> rows,
        AutoUpdateSettings settings,
        Func<string, bool> isRunning)
    {
        var automatic = settings.Mode == AutomationMode.Automatic;
        var excluded = new HashSet<string>(settings.ExcludedKeys, StringComparer.OrdinalIgnoreCase);
        var listed = new HashSet<string>(settings.ListedKeys, StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(settings.SourceIds, StringComparer.OrdinalIgnoreCase);

        var install = new List<AutoUpdateCandidate>();
        var admin = new List<AutoUpdateCandidate>();
        var running = new List<AutoUpdateCandidate>();
        var other = new List<AutoUpdateCandidate>();

        bool FilteredOut(AutoUpdateCandidate row) =>
            excluded.Contains(row.Key)
            || (settings.OnlyListed && !listed.Contains(row.Key))
            || (settings.OnlyCritical && !row.IsCritical)
            || (sources.Count > 0 && !sources.Contains(row.SourceId));

        // A source whose one install command moves every row cannot honour a per-row filter: when the user held
        // back (or ignored, or snoozed) any row of it, none of its rows may run by itself.
        var rowList = rows as IReadOnlyCollection<AutoUpdateCandidate> ?? rows.ToList();
        var heldWholeSources = new HashSet<string>(
            rowList.Where(r => r.InstallsWholeSource && (r.IsIgnored || r.IsSnoozed || FilteredOut(r))).Select(r => r.SourceId),
            StringComparer.OrdinalIgnoreCase);

        foreach (var row in rowList)
        {
            if (row.IsIgnored || row.IsSnoozed || row.IsManualOnly || row.IsOwnApp
                || row.Tier != SourceTier.A || !row.CanInstall)
                continue;

            if (FilteredOut(row) || (row.InstallsWholeSource && heldWholeSources.Contains(row.SourceId)))
            {
                other.Add(row);
                continue;
            }

            if ((settings.SkipRunning || automatic) && row.ExecutablePaths.Any(isRunning))
            {
                running.Add(row);
                continue;
            }

            if (automatic && row.NeedsAdmin)
                admin.Add(row);
            else
                install.Add(row);
        }

        return new AutoUpdateSelection(install, admin, running, other);
    }

    /// <summary>True for the row of this app itself (it has its own signed self-update path and never installs by itself).</summary>
    public static bool IsOwnApp(string id, string name, string? publisher = null)
    {
        if (id.Contains(OwnInstallerId, StringComparison.OrdinalIgnoreCase)
            || id.Contains("UltimateUpdater", StringComparison.OrdinalIgnoreCase))
            return true;

        var isOwnName = string.Equals(name, OwnAppName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, OldAppName, StringComparison.OrdinalIgnoreCase);
        return isOwnName && (publisher is null || string.Equals(publisher, "BGCoding", StringComparison.OrdinalIgnoreCase));
    }
}
