using System.Globalization;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Tests;

/// <summary>
/// No text in the app is set below 12 pixels. Smaller sizes were tried for dense rows and cost readability
/// for low-vision users; a row that does not fit at 12 gets more room (wider column, wrapping, less padding)
/// instead of a smaller font.
/// </summary>
public class MinimumFontSizeTests
{
    private const double Minimum = 12;

    // FontSize="10" and the style form <Setter Property="FontSize" Value="10" />.
    private static readonly Regex XamlAttribute = new(@"\bFontSize\s*=\s*""(?<n>[0-9]+(?:\.[0-9]+)?)""", RegexOptions.Compiled);
    private static readonly Regex XamlSetter = new(@"Property\s*=\s*""FontSize""\s+Value\s*=\s*""(?<n>[0-9]+(?:\.[0-9]+)?)""", RegexOptions.Compiled);

    // FontSize = 11 in an object initialiser or assignment (a trailing d or f is allowed).
    private static readonly Regex CodeAssignment = new(@"\bFontSize\s*=\s*(?<n>[0-9]+(?:\.[0-9]+)?)[dDfF]?\s*[,;)}]", RegexOptions.Compiled);

    [Fact]
    public void No_xaml_file_sets_a_font_size_below_twelve()
    {
        var hits = Scan("*.xaml", XamlAttribute, XamlSetter);
        Assert.True(hits.Count == 0, "Font size below 12 in XAML:" + Environment.NewLine + string.Join(Environment.NewLine, hits));
    }

    [Fact]
    public void No_code_file_sets_a_font_size_below_twelve()
    {
        var hits = Scan("*.cs", CodeAssignment);
        Assert.True(hits.Count == 0, "Font size below 12 in code:" + Environment.NewLine + string.Join(Environment.NewLine, hits));
    }

    [Theory]
    [InlineData("<TextBlock FontSize=\"11\" />", 1)]
    [InlineData("<TextBlock FontSize=\"11.5\" />", 1)]
    [InlineData("<Setter Property=\"FontSize\" Value=\"10\" />", 1)]
    [InlineData("<TextBlock FontSize=\"12\" />", 0)]
    [InlineData("<TextBlock FontSize=\"14\" />", 0)]
    [InlineData("<TextBlock FontSize=\"{StaticResource Body}\" />", 0)]
    public void The_xaml_patterns_catch_a_small_size_and_pass_a_large_one(string line, int expected)
    {
        Assert.Equal(expected, Below(line, XamlAttribute, XamlSetter) ? 1 : 0);
    }

    [Theory]
    [InlineData("var t = new TextBlock { FontSize = 11, Text = x };", 1)]
    [InlineData("FontSize = 10.5;", 1)]
    [InlineData("FontSize = 11d,", 1)]
    [InlineData("FontSize = 12,", 0)]
    [InlineData("FontSize = size,", 0)]
    public void The_code_pattern_catches_a_small_size_and_passes_a_large_one(string line, int expected)
    {
        Assert.Equal(expected, Below(line, CodeAssignment) ? 1 : 0);
    }

    private static bool Below(string line, params Regex[] patterns) =>
        patterns.Any(p => p.Matches(line).Any(m => Value(m) < Minimum));

    private static double Value(Match m) => double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);

    private static List<string> Scan(string pattern, params Regex[] patterns)
    {
        var root = RepoRoot();
        var src = Path.Combine(root, "src");
        var hits = new List<string>();
        foreach (var file in Directory.EnumerateFiles(src, pattern, SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                relative.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (Below(lines[i], patterns))
                    hits.Add($"{relative}:{i + 1}  {lines[i].Trim()}");
            }
        }

        return hits;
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
