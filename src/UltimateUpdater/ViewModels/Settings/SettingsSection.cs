namespace UltimateUpdater.ViewModels.Settings;

/// <summary>
/// A place on the settings page that another window can open it at. Used by
/// <c>MainViewModel.ShowSettingsAt</c>: the cleanup window's automation button calls
/// <c>ShowSettingsAt(SettingsSection.AutoCleanup)</c>; the startup guard link uses
/// <c>SettingsSection.StartupGuard</c>.
/// </summary>
public enum SettingsSection
{
    /// <summary>The page as it opens by default: scrolled to the top, the first section highlighted.</summary>
    Top,
    Scan,
    Automation,
    AutoUpdate,
    AutoCleanup,
    StartupGuard,
    Install,
    Cleanup,
    Data,
    Notify,
    Appearance,
    Startup,
    Updates,
    Advanced,
    About,
}

/// <summary>Maps a <see cref="SettingsSection"/> to the named element that lands at the top of the page and to
/// the entry of the section list that is highlighted for it.</summary>
public static class SettingsSections
{
    private static readonly IReadOnlyDictionary<SettingsSection, string> Targets = new Dictionary<SettingsSection, string>
    {
        [SettingsSection.Scan] = "ScanHeader",
        [SettingsSection.Automation] = "AutomationHeader",
        [SettingsSection.AutoUpdate] = "AutoUpdateCard",
        [SettingsSection.AutoCleanup] = "AutoCleanupCard",
        [SettingsSection.StartupGuard] = "StartupGuardCard",
        [SettingsSection.Install] = "InstallHeader",
        [SettingsSection.Cleanup] = "CleanupHeader",
        [SettingsSection.Data] = "DataHeader",
        [SettingsSection.Notify] = "NotifyHeader",
        [SettingsSection.Appearance] = "AppearanceHeader",
        [SettingsSection.Startup] = "StartupHeader",
        [SettingsSection.Updates] = "UpdatesHeader",
        [SettingsSection.Advanced] = "AdvancedHeader",
        [SettingsSection.About] = "AboutExpander",
    };

    // Cards inside a section highlight the section's own header entry.
    private static readonly IReadOnlyDictionary<string, string> EntryOfCard = new Dictionary<string, string>
    {
        ["AutoUpdateCard"] = "AutomationHeader",
        ["AutoCleanupCard"] = "AutomationHeader",
        ["StartupGuardCard"] = "AutomationHeader",
    };

    /// <summary>The element name that is scrolled to the top of the page, or null for <see cref="SettingsSection.Top"/> (offset 0).</summary>
    public static string? TargetName(SettingsSection section) =>
        Targets.TryGetValue(section, out var name) ? name : null;

    /// <summary>The tag of the section list entry that is highlighted when <paramref name="targetName"/> is shown.</summary>
    public static string EntryTag(string targetName) =>
        EntryOfCard.TryGetValue(targetName, out var entry) ? entry : targetName;
}
