using System.Xml.Linq;

namespace UltimateUpdater.Tests;

/// <summary>
/// A focus cue drawn by our own templates (ring, accent border, revealed hover button) must only show for keyboard
/// focus: every trigger on IsFocused, IsKeyboardFocused or IsKeyboardFocusWithin has to be a MultiTrigger (or
/// MultiDataTrigger) that also names KeyboardFocusCue.IsActive. A plain Trigger leaves a ring behind after a mouse click.
/// </summary>
public class FocusCueXamlTests
{
    private static readonly string[] FocusProperties = ["IsFocused", "IsKeyboardFocused", "IsKeyboardFocusWithin"];
    private const string Cue = "KeyboardFocusCue.IsActive";

    [Fact]
    public void Every_focus_trigger_in_the_app_also_waits_for_the_keyboard_cue()
    {
        var violations = new List<string>();
        foreach (var file in XamlFiles())
            violations.AddRange(Violations(file, XDocument.Load(file, LoadOptions.SetLineInfo)));

        Assert.True(violations.Count == 0,
            "Focus triggers that ignore KeyboardFocusCue.IsActive:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_scan_flags_a_plain_focus_trigger_and_accepts_a_cue_guarded_one()
    {
        const string plain = "<Style xmlns='x'><Style.Triggers><Trigger Property='IsKeyboardFocused' Value='True'/></Style.Triggers></Style>";
        const string guarded = "<Style xmlns='x'><Style.Triggers><MultiTrigger><MultiTrigger.Conditions>" +
                               "<Condition Property='IsKeyboardFocused' Value='True'/>" +
                               "<Condition Property='behaviors:KeyboardFocusCue.IsActive' Value='True'/>" +
                               "</MultiTrigger.Conditions></MultiTrigger></Style.Triggers></Style>";
        const string bareCondition = "<Style xmlns='x'><MultiTrigger><MultiTrigger.Conditions>" +
                                     "<Condition Property='IsKeyboardFocused' Value='True'/>" +
                                     "<Condition Property='IsMouseOver' Value='True'/>" +
                                     "</MultiTrigger.Conditions></MultiTrigger></Style>";
        const string dataGuarded = "<Style xmlns='x'><MultiDataTrigger><MultiDataTrigger.Conditions>" +
                                   "<Condition Binding=\"{Binding IsKeyboardFocusWithin, ElementName=Card}\" Value='True'/>" +
                                   "<Condition Binding=\"{Binding Path=(behaviors:KeyboardFocusCue.IsActive), ElementName=Card}\" Value='True'/>" +
                                   "</MultiDataTrigger.Conditions></MultiDataTrigger></Style>";
        const string dataPlain = "<Style xmlns='x'><DataTrigger Binding=\"{Binding IsKeyboardFocusWithin, ElementName=Card}\" Value='True'/></Style>";

        Assert.Single(Violations("plain", XDocument.Parse(plain)));
        Assert.Empty(Violations("guarded", XDocument.Parse(guarded)));
        Assert.Single(Violations("bare", XDocument.Parse(bareCondition)));
        Assert.Empty(Violations("dataGuarded", XDocument.Parse(dataGuarded)));
        Assert.Single(Violations("dataPlain", XDocument.Parse(dataPlain)));
    }

    private static List<string> Violations(string file, XDocument document)
    {
        var found = new List<string>();
        foreach (var element in document.Descendants())
        {
            var name = element.Name.LocalName;
            var line = ((System.Xml.IXmlLineInfo)element).HasLineInfo() ? ((System.Xml.IXmlLineInfo)element).LineNumber : 0;
            var where = $"{Path.GetFileName(file)}:{line}";

            if (name == "Trigger" && FocusProperties.Contains((string?)element.Attribute("Property")))
                found.Add($"{where}  plain Trigger on {(string?)element.Attribute("Property")}");
            else if (name == "DataTrigger" && NamesFocus((string?)element.Attribute("Binding")))
                found.Add($"{where}  plain DataTrigger on a focus property");
            else if (name == "Condition" && element.Parent is { } conditions)
            {
                var property = (string?)element.Attribute("Property");
                var binding = (string?)element.Attribute("Binding");
                var isFocus = (property is not null && FocusProperties.Contains(property)) || NamesFocus(binding);
                if (isFocus && !conditions.Elements().Any(c => ((string?)c.Attribute("Property") ?? (string?)c.Attribute("Binding") ?? "").Contains(Cue)))
                    found.Add($"{where}  focus condition without {Cue}");
            }
        }

        return found;
    }

    private static bool NamesFocus(string? binding) =>
        binding is not null && FocusProperties.Any(p => binding.Contains(p, StringComparison.Ordinal));

    private static IEnumerable<string> XamlFiles()
    {
        var root = RepoRoot();
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(Path.Combine(root, "src"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"));
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UltimateUpdater.slnx")))
            directory = directory.Parent;

        Assert.True(directory is not null, "the repository root is not above the test binaries any more");
        return directory!.FullName;
    }
}
