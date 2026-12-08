namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// The keys of the uninstaller window as data, for the help window's section. Only what the window really does is
/// listed (<c>UninstallerShortcutsTests</c> compares the list with the window's key code): F5 and F1 are key bindings,
/// Ctrl+F is handled by the window, Esc by <c>DialogKeyboard.CloseOnEscape</c> with the search clear first, and Space,
/// Shift+Click and Ctrl+A by the row list. Each description is a <c>Strings*.resx</c> key.
/// </summary>
public static class UninstallerShortcuts
{
    public static IReadOnlyList<(string Keys, string DescriptionKey)> All { get; } =
    [
        ("F5", "UninstallerKeyRefresh"),
        ("Ctrl+F", "UninstallerKeySearch"),
        ("Esc", "UninstallerKeyEsc"),
        ("Space", "HelpKeyRowSpace"),
        ("Shift+Click", "HelpKeyRowShiftClick"),
        ("Ctrl+A", "UninstallerKeySelectAll"),
        ("F1", "HelpKeyHelp"),
    ];
}
