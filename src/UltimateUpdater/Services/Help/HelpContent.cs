using UltimateUpdater.ViewModels.Startup;
using UltimateUpdater.ViewModels.Uninstall;
using UltimateUpdater.Views.Behaviors;

namespace UltimateUpdater.Services.Help;

/// <summary>Which window a help request comes from; the help window opens on that window's shortcut section.</summary>
public enum HelpTopic
{
    Main,
    Cleanup,
    Uninstaller,
    Autostart,
    Settings,
}

/// <summary>One block of the help window's shortcut list: a heading and its key lines. Both keys name <c>Strings*.resx</c> entries.</summary>
public sealed record ShortcutSection(HelpTopic Topic, string TitleKey, IReadOnlyList<KeyboardShortcuts.HelpLine> Lines);

/// <summary>
/// Where the help window's keyboard shortcuts live, one place for every window. The main window's list is built from
/// <see cref="KeyboardShortcuts"/>, the same table its key bindings and tooltips read, so help and behaviour cannot drift.
/// A window that owns its own keys adds a section through <see cref="Register"/> instead of editing this file.
/// </summary>
public static class HelpContent
{
    private static readonly Lock Gate = new();
    private static List<ShortcutSection> _sections = BuiltIn();

    /// <summary>The sections in display order: main window, table rows, then the other windows.</summary>
    public static IReadOnlyList<ShortcutSection> Sections
    {
        get
        {
            lock (Gate)
                return [.. _sections];
        }
    }

    /// <summary>
    /// Adds a section, or replaces the one it supersedes: the section of the same topic with the same title or, when
    /// the topic has only one section, that one. Anything else is appended.
    /// </summary>
    public static void Register(ShortcutSection section)
    {
        ArgumentNullException.ThrowIfNull(section);

        lock (Gate)
        {
            var sameTopic = _sections.Where(existing => existing.Topic == section.Topic).ToList();
            var replaced = sameTopic.FirstOrDefault(existing => existing.TitleKey == section.TitleKey)
                ?? (sameTopic.Count == 1 ? sameTopic[0] : null);

            var next = new List<ShortcutSection>(_sections);
            if (replaced is null)
                next.Add(section);
            else
                next[next.IndexOf(replaced)] = section;
            _sections = next;
        }
    }

    /// <summary>Test seam: back to the built-in sections.</summary>
    internal static void Reset()
    {
        lock (Gate)
            _sections = BuiltIn();
    }

    private static List<ShortcutSection> BuiltIn() =>
    [
        new(HelpTopic.Main, "HelpKeysMain", [.. KeyboardShortcuts.All.Select(entry => new KeyboardShortcuts.HelpLine(entry.Gesture, entry.LabelKey))]),
        new(HelpTopic.Main, "HelpKeysTable", [.. KeyboardShortcuts.TableRowKeys]),
        new(HelpTopic.Cleanup, "CleanupTitle", WindowKeys()),
        new(HelpTopic.Uninstaller, "UninstallerTitle", [.. UninstallerShortcuts.All.Select(line => new KeyboardShortcuts.HelpLine(line.Keys, line.DescriptionKey))]),
        new(HelpTopic.Autostart, "StartupTitle", [.. StartupShortcuts.All.Select(line => new KeyboardShortcuts.HelpLine(line.Keys, line.DescriptionKey))]),
        new(HelpTopic.Settings, "SettingsTitle", [.. SettingsKeys()]),
    ];

    /// <summary>Ctrl+F, Esc and F1 of the cleanup window: the search box, the close key and help.</summary>
    private static KeyboardShortcuts.HelpLine[] WindowKeys() =>
    [
        new("Ctrl+F", "UninstallerKeySearch"),
        new("Esc", "HelpKeyCloseWindow"),
        new("F1", "HelpKeyHelp"),
    ];

    /// <summary>The settings window: Ctrl+F jumps into its search, Esc clears the search before it closes, F1 opens help.</summary>
    private static KeyboardShortcuts.HelpLine[] SettingsKeys() =>
    [
        new("Ctrl+F", "UninstallerKeySearch"),
        new("Esc", "UninstallerKeyEsc"),
        new("F1", "HelpKeyHelp"),
    ];
}
