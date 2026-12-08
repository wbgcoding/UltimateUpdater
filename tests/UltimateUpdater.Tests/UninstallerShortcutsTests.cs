using System.Text.RegularExpressions;
using System.Xml.Linq;
using UltimateUpdater.Services.Help;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The uninstaller's shortcut list (the data the help window shows): every line is described in every language, and no key of the window is missing from it.</summary>
public class UninstallerShortcutsTests
{
    private static readonly string SourceDirectory = FindSourceDirectory();

    [Fact]
    public void Every_listed_shortcut_has_a_description_in_every_locale_file()
    {
        var files = Directory.EnumerateFiles(Path.Combine(SourceDirectory, "Resources"), "Strings*.resx").ToList();
        Assert.True(files.Count >= 12, "Expected the neutral resx and 11 locale files.");

        var problems = new List<string>();
        foreach (var file in files)
        {
            var values = XDocument.Load(file).Descendants("data")
                .ToDictionary(data => (string)data.Attribute("name")!, data => (string?)data.Element("value") ?? string.Empty);
            foreach (var key in UninstallerShortcuts.All.Select(line => line.DescriptionKey))
            {
                if (!values.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text))
                    problems.Add($"{Path.GetFileName(file)}: '{key}' has no text");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.Equal(UninstallerShortcuts.All.Count, UninstallerShortcuts.All.Select(line => line.Keys).Distinct().Count());
    }

    [Fact]
    public void Every_key_binding_of_the_window_is_listed()
    {
        var xaml = XDocument.Load(Path.Combine(SourceDirectory, "Views", "Uninstall", "UninstallerWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(SourceDirectory, "Views", "Uninstall", "UninstallerWindow.xaml.cs"));

        var used = xaml.Descendants().Where(element => element.Name.LocalName == "KeyBinding")
            .Select(element => (string?)element.Attribute("Key") ?? throw new InvalidOperationException("KeyBinding without Key"))
            .Concat(Regex.Matches(code, @"\bKey\.(\w+)").Select(match => match.Groups[1].Value))
            .ToHashSet();

        // The Escape and F1 keys are wired by helpers rather than named in the window.
        if (code.Contains("CloseOnEscape", StringComparison.Ordinal))
            used.Add("Esc");
        if (code.Contains("BindF1", StringComparison.Ordinal))
            used.Add("F1");

        Assert.NotEmpty(used);

        // The last part of a gesture names its key ("Ctrl+F" is F); the mouse gesture is not a key.
        var listed = UninstallerShortcuts.All.Select(line => line.Keys.Split('+')[^1]).ToHashSet();
        var missing = used.Where(key => !listed.Contains(key)).ToList();

        Assert.True(missing.Count == 0, "Keys of the uninstaller window that the help does not list: " + string.Join(", ", missing));
    }

    [Fact]
    public void The_help_window_shows_this_list_for_the_uninstaller()
    {
        var section = Assert.Single(HelpContent.Sections, entry => entry.Topic == HelpTopic.Uninstaller);

        Assert.Equal(UninstallerShortcuts.All.Select(line => line.Keys), section.Lines.Select(line => line.Keys));
        Assert.Equal(UninstallerShortcuts.All.Select(line => line.DescriptionKey), section.Lines.Select(line => line.DescriptionKey));
    }

    private static string FindSourceDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "UltimateUpdater");
            if (Directory.Exists(Path.Combine(candidate, "Resources")))
                return candidate;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/UltimateUpdater from the test output path.");
    }
}
