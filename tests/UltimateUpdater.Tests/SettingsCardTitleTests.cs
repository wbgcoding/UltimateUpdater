using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace UltimateUpdater.Tests;

/// <summary>A settings row title is a label, not a sentence: none of the bound titles ends in a full stop, in any language.</summary>
public class SettingsCardTitleTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly Regex LocKey = new(@"^\{Binding Loc\[(?<key>[A-Za-z0-9_]+)\]\}$", RegexOptions.Compiled);

    [Fact]
    public void No_bound_card_title_ends_in_a_full_stop()
    {
        var root = FindRoot();
        var keys = ViewSources.WindowFiles(Path.Combine(root, "src", "UltimateUpdater", "Views"), "SettingsWindow.xaml")
            .Select(XDocument.Load)
            .SelectMany(d => d.Descendants(Wpf + "TextBlock"))
            .Where(t => (string?)t.Attribute("Style") == "{StaticResource CardTitle}")
            .Select(t => LocKey.Match((string?)t.Attribute("Text") ?? ""))
            .Where(m => m.Success)
            .Select(m => m.Groups["key"].Value)
            .Distinct()
            .ToList();
        Assert.NotEmpty(keys);

        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "UltimateUpdater", "Resources"), "Strings*.resx"))
        {
            var values = XDocument.Load(file).Root!.Elements("data")
                .ToDictionary(d => (string)d.Attribute("name")!, d => ((string?)d.Element("value") ?? "").TrimEnd());
            foreach (var key in keys)
            {
                if (values.TryGetValue(key, out var text) && (text.EndsWith('.') || text.EndsWith('\u3002')))
                    offenders.Add($"{Path.GetFileName(file)}:{key}");
            }
        }

        Assert.True(offenders.Count == 0, "card titles ending in a full stop: " + string.Join(", ", offenders));
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "UltimateUpdater", "Views")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root from the test output path.");
    }
}
