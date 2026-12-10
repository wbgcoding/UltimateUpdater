using System.Windows.Input;

namespace UltimateUpdater.Views.Behaviors;

/// <summary>
/// The one static table every keyboard shortcut comes from, beyond a row's own local ones (Alt+Up/Down reorder,
/// Space/Enter/Delete on a focused row, documented at their handlers in MainWindow.xaml.cs). The tooltips
/// (<see cref="ShortcutTooltipConverter"/>) and the F1 help (<see cref="Popups.HelpWindow"/>) read these same
/// entries, so they cannot drift from what the key binding fires.
///
/// Gesture text is plain key names (Ctrl, Enter, F1, a raw comma) rather than each language's word for a
/// modifier: a shortcut names a physical key combination, not prose.
/// </summary>
public static class KeyboardShortcuts
{
    /// <summary>LabelKey is the SAME localization key the matching control's own label or placeholder
    /// already binds through, so a lookup by that key can never name the wrong action.</summary>
    public sealed record Entry(string LabelKey, string Gesture, Key Key, ModifierKeys Modifiers);

    public static readonly Entry[] All =
    [
        new("ScanButton", "F5", Key.F5, ModifierKeys.None),
        new("SelectAllButton", "Ctrl+A", Key.A, ModifierKeys.Control),
        new("InstallSelectedButton", "Ctrl+Enter", Key.Enter, ModifierKeys.Control),
        new("SearchPlaceholder", "Ctrl+F", Key.F, ModifierKeys.Control),
        new("CleanupTitle", "Ctrl+L", Key.L, ModifierKeys.Control),
        new("UninstallerTitle", "Ctrl+U", Key.U, ModifierKeys.Control),
        new("StartupTitle", "Ctrl+T", Key.T, ModifierKeys.Control),
        new("HistoryButton", "Ctrl+H", Key.H, ModifierKeys.Control),
        new("SettingsButton", "Ctrl+,", Key.OemComma, ModifierKeys.Control),
        new("HelpTitle", "F1", Key.F1, ModifierKeys.None),
        new("UndoButton", "Ctrl+Z", Key.Z, ModifierKeys.Control),
    ];

    /// <summary>One line of the help window's shortcut list: the keys as shown, and the localization key of what they do.</summary>
    public sealed record HelpLine(string Keys, string DescriptionKey);

    /// <summary>The keys that work on a focused row or its neighbours, handled where the control lives (the table's list, the install band, the source pills) rather than as window key bindings.</summary>
    public static readonly HelpLine[] TableRowKeys =
    [
        new("Space", "HelpKeyRowSpace"),
        new("Shift+Click", "HelpKeyRowShiftClick"),
        new("Enter", "HelpKeyRowEnter"),
        new("Delete", "IgnoreButton"),
        new("Alt+Up / Alt+Down", "HelpKeyQueueReorder"),
        new("Esc", "HelpKeySearchEscape"),
        new("Ctrl+C", "HelpKeyCopyPillError"),
    ];
}
