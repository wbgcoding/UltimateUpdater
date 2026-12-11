using System.Windows.Input;
using System.Xml.Linq;
using UltimateUpdater.Services.Help;
using UltimateUpdater.Views.Behaviors;
using Xunit;

namespace UltimateUpdater.Tests;

/// <summary>The help window's data: every shortcut line is described in every language, the main window's list matches its real key bindings, and the prose exists in English and German only.</summary>
public class HelpContentTests
{
    private static readonly string SourceDirectory = FindSourceDirectory();
    private static readonly string ResourcesDirectory = Path.Combine(SourceDirectory, "Resources");

    [Fact]
    public void Every_section_line_has_a_description_in_every_locale()
    {
        var files = new[] { "Strings.resx" }
            .Concat(Directory.EnumerateFiles(ResourcesDirectory, "Strings.*.resx").Select(path => Path.GetFileName(path)!))
            .ToList();
        Assert.True(files.Count >= 12, "Expected the neutral resx and 11 locale files.");

        var wanted = HelpContent.Sections
            .SelectMany(section => section.Lines.Select(line => line.DescriptionKey).Append(section.TitleKey))
            .Distinct()
            .ToList();
        Assert.NotEmpty(wanted);

        var problems = new List<string>();
        foreach (var file in files)
        {
            var values = ReadValues(file);
            foreach (var key in wanted.Where(key => !values.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text)))
                problems.Add($"{file}: '{key}' has no text");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Every_main_window_key_binding_is_listed()
    {
        var xaml = XDocument.Load(Path.Combine(SourceDirectory, "Views", "Main", "MainWindow.xaml"));
        var bound = xaml.Descendants()
            .Where(element => element.Name.LocalName == "KeyBinding")
            .Select(element => (
                Key: Enum.Parse<Key>((string?)element.Attribute("Key") ?? throw new InvalidOperationException("KeyBinding without Key")),
                Modifiers: Enum.Parse<ModifierKeys>((string?)element.Attribute("Modifiers") ?? "None")))
            .ToHashSet();
        Assert.NotEmpty(bound);

        var listed = KeyboardShortcuts.All.Select(entry => (entry.Key, entry.Modifiers)).ToHashSet();
        var mainSection = HelpContent.Sections.First(section => section is { Topic: HelpTopic.Main, TitleKey: "HelpKeysMain" });

        Assert.Equal(bound.OrderBy(b => b.Key).ThenBy(b => b.Modifiers), listed.OrderBy(b => b.Key).ThenBy(b => b.Modifiers));
        Assert.Equal(KeyboardShortcuts.All.Select(entry => entry.Gesture), mainSection.Lines.Select(line => line.Keys));
    }

    [Fact]
    public void Register_replaces_the_section_of_the_same_topic()
    {
        try
        {
            HelpContent.Reset();
            var before = HelpContent.Sections.Count;
            Assert.Single(HelpContent.Sections, section => section.Topic == HelpTopic.Autostart);

            // A topic with two sections and no title match gets the new one appended.
            HelpContent.Register(new ShortcutSection(HelpTopic.Main, "HelpKeyHelp", [new("A", "HelpKeyHelp")]));
            Assert.Equal(before + 1, HelpContent.Sections.Count);

            // A topic with one section takes the new lines whatever the title.
            HelpContent.Register(new ShortcutSection(HelpTopic.Autostart, "HelpKeysTable", [new("B", "HelpKeyCloseWindow")]));
            var autostart = HelpContent.Sections.Where(section => section.Topic == HelpTopic.Autostart).ToList();
            Assert.Equal(before + 1, HelpContent.Sections.Count);
            var only = Assert.Single(autostart);
            Assert.Equal("B", Assert.Single(only.Lines).Keys);

            // A topic with a section already there (cleanup) keeps its position and takes the new lines.
            var position = HelpContent.Sections.ToList().FindIndex(section => section.Topic == HelpTopic.Cleanup);
            HelpContent.Register(new ShortcutSection(HelpTopic.Cleanup, "CleanupTitle", [new("X", "HelpKeyHelp")]));
            Assert.Equal(HelpTopic.Cleanup, HelpContent.Sections[position].Topic);
            Assert.Equal("X", Assert.Single(HelpContent.Sections[position].Lines).Keys);
            Assert.Equal(before + 1, HelpContent.Sections.Count);
        }
        finally
        {
            HelpContent.Reset();
        }
    }

    [Fact]
    public void Help_strings_exist_in_english_and_german_and_nowhere_else()
    {
        var files = Directory.EnumerateFiles(ResourcesDirectory, "HelpStrings*.resx")
            .Select(path => Path.GetFileName(path)!)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(["HelpStrings.de.resx", "HelpStrings.resx"], files);

        var english = ReadValues("HelpStrings.resx");
        var german = ReadValues("HelpStrings.de.resx");
        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), german.Keys.Order(StringComparer.Ordinal));
        Assert.All(english.Concat(german), pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"'{pair.Key}' is empty"));
    }

    [Fact]
    public void Help_localization_falls_back_to_english_for_other_languages()
    {
        var english = HelpLocalization.Get("HelpStartTitle", new System.Globalization.CultureInfo("en"));
        var german = HelpLocalization.Get("HelpStartTitle", new System.Globalization.CultureInfo("de"));
        var french = HelpLocalization.Get("HelpStartTitle", new System.Globalization.CultureInfo("fr"));

        Assert.NotEqual(english, german);
        Assert.Equal(english, french);
        Assert.Equal("NoSuchKey", HelpLocalization.Get("NoSuchKey", new System.Globalization.CultureInfo("en")));
    }

    /// <summary>
    /// A window that binds F1 or Ctrl+F in its code must have a help section that names the key. The windows are read
    /// from their source, so a new window or key that skips the help list fails here.
    /// </summary>
    [Theory]
    [InlineData(HelpTopic.Cleanup, "Views/Cleanup/CleanupWindow.xaml.cs", true)]
    [InlineData(HelpTopic.Uninstaller, "Views/Uninstall/UninstallerWindow.xaml.cs", true)]
    [InlineData(HelpTopic.Autostart, "Views/Startup/StartupWindow.xaml.cs", true)]
    [InlineData(HelpTopic.Settings, "Views/Settings/SettingsWindow.xaml.cs", false)]
    [InlineData(HelpTopic.Settings, "Views/Settings/SettingsWindow.Search.cs", true)]
    public void A_window_that_binds_keys_has_a_help_section_naming_them(HelpTopic topic, string relativePath, bool searchKey)
    {
        var source = File.ReadAllText(Path.Combine(SourceDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var keys = HelpContent.Sections.Where(section => section.Topic == topic).SelectMany(section => section.Lines).Select(line => line.Keys).ToList();
        Assert.NotEmpty(keys);

        if (source.Contains($"BindF1(this, HelpTopic.{topic})"))
            Assert.Contains("F1", keys);

        if (searchKey)
        {
            Assert.True(source.Contains("Key.F") || source.Contains("ApplicationCommands.Find"), $"{relativePath} no longer handles Ctrl+F: drop the case");
            Assert.Contains("Ctrl+F", keys);
        }
        else
        {
            Assert.Contains($"BindF1(this, HelpTopic.{topic})", source);
        }
    }

    private static Dictionary<string, string> ReadValues(string fileName) =>
        XDocument.Load(Path.Combine(ResourcesDirectory, fileName))
            .Descendants("data")
            .ToDictionary(
                data => (string)data.Attribute("name")!,
                data => (string?)data.Element("value") ?? string.Empty);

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

    /// <summary>The help prose names buttons and settings by their label. When a label is renamed, the sentence that quotes it has to change with it: this holds the quoted words to the current labels.</summary>
    [Fact]
    public void Help_text_quotes_existing_labels()
    {
        var quoted = new (string HelpKey, string LabelKey)[]
        {
            ("HelpStartBody", "ScanButton"),
            ("HelpStartBody", "InstallSelectedButton"),
            ("HelpTableBody", "CategoryManualUpdate"),
            ("HelpTip4", "SettingsCloseToTray"),
            ("HelpProblemBody", "HelpReportProblem"),
            ("HelpProblemBody", "HelpSaveDiagnostics"),
        };

        var englishLabels = ReadValues("Strings.resx");
        var germanLabels = ReadValues("Strings.de.resx");
        var englishHelp = ReadValues("HelpStrings.resx");
        var germanHelp = ReadValues("HelpStrings.de.resx");

        var problems = new List<string>();
        foreach (var (helpKey, labelKey) in quoted)
        {
            // The sentence may quote only the start of a long label ("Close to tray instead of exiting" as "Close to tray").
            if (!englishHelp[helpKey].Contains(englishLabels[labelKey]) && !englishHelp[helpKey].Contains(Shorten(englishLabels[labelKey])))
                problems.Add($"{helpKey} (en) does not quote '{englishLabels[labelKey]}'");
            if (!germanHelp[helpKey].Contains(germanLabels[labelKey]) && !germanHelp[helpKey].Contains(Shorten(germanLabels[labelKey])))
                problems.Add($"{helpKey} (de) does not quote '{germanLabels[labelKey]}'");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>The label without a trailing "instead of ..." clause, the way the help text quotes the two long ones.</summary>
    private static string Shorten(string label)
    {
        var index = label.IndexOf(" instead of", StringComparison.Ordinal);
        return index > 0 ? label[..index] : label;
    }
}
