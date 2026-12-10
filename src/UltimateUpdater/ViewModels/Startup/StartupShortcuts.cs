namespace UltimateUpdater.ViewModels.Startup;

/// <summary>
/// The keys of the Startup window as data, for the help window's section: F5 refreshes, Ctrl+F is handled by the window,
/// Esc clears the search before it closes, F1 opens help. Each description is a <c>Strings*.resx</c> key shared with the
/// uninstaller, whose window answers to the same keys.
/// </summary>
public static class StartupShortcuts
{
    public static IReadOnlyList<(string Keys, string DescriptionKey)> All { get; } =
    [
        ("F5", "UninstallerKeyRefresh"),
        ("Ctrl+F", "UninstallerKeySearch"),
        ("Esc", "UninstallerKeyEsc"),
        ("F1", "HelpKeyHelp"),
    ];
}
