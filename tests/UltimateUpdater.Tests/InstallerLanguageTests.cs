using System.Text.RegularExpressions;

namespace UltimateUpdater.Tests;

public partial class InstallerScriptTests
{
    private static string Section(string script, string name)
    {
        var match = Regex.Match(script, @"(?ms)^\[" + Regex.Escape(name) + @"\]\s*\r?\n(.*?)(?=^\[|\z)");
        Assert.True(match.Success, $"Missing section: {name}");
        return match.Groups[1].Value;
    }

    [Fact]
    public void Every_app_locale_has_a_setup_language()
    {
        var resources = Path.Combine(RepoRootForScripts(), "src", "UltimateUpdater", "Resources");
        var expected = Directory.EnumerateFiles(resources, "Strings*.resx")
            .Select(path => Path.GetFileNameWithoutExtension(path) switch
            {
                "Strings" => "en",
                "Strings.zh-Hans" => "zh",
                var name => name["Strings.".Length..]
            });
        var entries = LanguageEntries(Script());
        var names = entries.Select(entry => entry.Groups[1].Value);

        Assert.Equal(expected.Order(StringComparer.Ordinal).ToArray(), names.Order(StringComparer.Ordinal).ToArray());
        Assert.All(entries, entry => Assert.Equal(
            entry.Groups[1].Value == "de" ? "license.de.txt" : "license.en.txt", entry.Groups[3].Value));
    }

    private static MatchCollection LanguageEntries(string script)
    {
        var lines = Section(script, "Languages").Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length != 0 && !line.StartsWith(';'))
            .ToArray();
        var entries = Regex.Matches(string.Join("\n", lines),
            @"(?m)^Name:\s*""([^""]+)"";\s*MessagesFile:\s*""([^""]+)"";\s*LicenseFile:\s*""([^""]+)""$");
        Assert.NotEmpty(entries);
        Assert.Equal(lines.Length, entries.Count);
        return entries;
    }

    [Fact]
    public void Every_language_has_every_custom_message()
    {
        var script = Script();
        var languages = LanguageEntries(script).Select(entry => entry.Groups[1].Value).ToHashSet();
        var messages = Regex.Matches(Section(script, "CustomMessages"), @"(?m)^([\w-]+)\.(\w+)=([^\r\n]+)")
            .Select(match => (Language: match.Groups[1].Value, Key: match.Groups[2].Value, Value: match.Groups[3].Value))
            .ToArray();
        Assert.True(languages.SetEquals(messages.Select(message => message.Language)));
        var expected = messages.Where(message => message.Language == "en")
            .ToDictionary(message => message.Key, message => message.Value);
        Assert.NotEmpty(expected);
        foreach (var group in messages.GroupBy(message => message.Language))
        {
            var actual = group.ToDictionary(message => message.Key, message => message.Value);
            Assert.True(actual.Keys.ToHashSet().SetEquals(expected.Keys), $"Custom messages differ for {group.Key}");
            foreach (var (key, value) in actual)
            {
                Assert.False(string.IsNullOrWhiteSpace(value), $"Empty message: {group.Key}.{key}");
                Assert.Equal(MessageTokens(expected[key]), MessageTokens(value));
            }
        }
    }

    private static string[] MessageTokens(string value) =>
        Regex.Matches(value, @"\{#\w+\}|%\d+")
            .Select(match => match.Value).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void Every_messages_file_exists()
    {
        var installer = Path.Combine(RepoRootForScripts(), "installer");
        var compiler = FindCompiler();
        foreach (Match entry in LanguageEntries(Script()))
        {
            var path = entry.Groups[2].Value;
            if (path.StartsWith("compiler:", StringComparison.OrdinalIgnoreCase))
            {
                if (compiler is null) continue;
                path = Path.Combine(compiler, path["compiler:".Length..]);
            }
            else
            {
                path = Path.Combine(installer, path);
            }
            Assert.True(File.Exists(path), $"Missing messages file: {path}");
        }
    }

    private static string? FindCompiler()
    {
        var inPath = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim('"'), "ISCC.exe"))
            .Prepend(Path.Combine(Environment.CurrentDirectory, "ISCC.exe"))
            .LastOrDefault(File.Exists);
        if (inPath is not null) return Path.GetDirectoryName(inPath);

        return new[]
        {
            InnoDirectory("LOCALAPPDATA", @"Programs\Inno Setup 6"),
            InnoDirectory("ProgramFiles(x86)", "Inno Setup 6"),
            InnoDirectory("ProgramFiles", "Inno Setup 6")
        }.FirstOrDefault(directory => directory is not null && File.Exists(Path.Combine(directory, "ISCC.exe")));
    }

    private static string? InnoDirectory(string variable, string relative) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } directory
            ? Path.Combine(directory, relative)
            : null;
}
