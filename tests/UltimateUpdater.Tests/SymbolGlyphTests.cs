using System.Buffers.Binary;
using System.Reflection;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Tests;

/// <summary>
/// Every Fluent symbol the app names has to come out of WPF-UI as a glyph the bundled icon font holds.
/// Two things go wrong silently: a name whose code point the font has no glyph for, and (in the 4.3.0
/// control) a name whose code point lies above U+FFFF, which the control turns into two unrelated
/// characters, so the icon shows as a letter from another script. Neither throws anywhere.
/// </summary>
[Trait("Layer", "Logic")]
public class SymbolGlyphTests
{
    // Symbol="Name" inside one XAML tag; the tag text is kept to see whether it is drawn filled.
    private static readonly Regex XamlTag = new(
        @"<[A-Za-z][\w:.]*\s[^<>]*?\bSymbol\s*=\s*""(?<name>[A-Za-z][A-Za-z0-9]*)""[^<>]*>",
        RegexOptions.Compiled);

    private static readonly Regex XamlFilled = new(@"\bFilled\s*=\s*""True""", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CodeReference = new(@"\bSymbol(?<kind>Regular|Filled)\.(?<name>[A-Za-z][A-Za-z0-9]*)\b", RegexOptions.Compiled);

    [Fact]
    public void Every_symbol_the_app_uses_is_drawn_from_a_glyph_of_the_icon_font()
    {
        var regular = LoadGlyphMap("FluentSystemIcons-Regular");
        var filled = LoadGlyphMap("FluentSystemIcons-Filled");

        var problems = new List<string>();
        foreach (var use in CollectUses())
        {
            if (!Enum.TryParse<SymbolRegular>(use.Name, out var symbol) || !Enum.IsDefined(symbol))
            {
                problems.Add($"{use.Where}  {use.Name} is not a WPF-UI symbol at all");
                continue;
            }

            // Empty is the deliberate "no icon" value, it draws nothing on purpose.
            if (symbol == SymbolRegular.Empty)
                continue;

            var problem = Check(symbol, use.Filled, use.Filled ? filled : regular);
            if (problem is not null)
                problems.Add($"{use.Where}  {use.Name} {problem}");
        }

        Assert.True(problems.Count == 0,
            "Symbols that do not render as their icon:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void The_scan_finds_the_symbols_the_app_uses()
    {
        // Guards the scan itself: a broken path or regex would otherwise pass the real test with nothing to check.
        var names = CollectUses().Select(use => use.Name).ToHashSet();
        Assert.Contains("Broom24", names);
        Assert.Contains("Stop24", names);
        Assert.True(names.Count > 50, $"only {names.Count} distinct symbols found");
    }

    [Fact]
    public void The_check_tells_a_working_symbol_from_two_broken_ones()
    {
        var regular = LoadGlyphMap("FluentSystemIcons-Regular");

        Assert.Null(Check(SymbolRegular.Broom24, filled: false, regular));

        // Above U+FFFF the control hands the font a different character than the symbol stands for.
        Assert.NotNull(Check(SymbolRegular.ArrowExpandAll24, filled: false, regular));

        // A code point the font does not hold.
        Assert.NotNull(Check(SymbolRegular.Broom24, filled: false, new HashSet<int>()));
    }

    /// <summary>Null when the symbol renders as its glyph, else what is wrong with it.</summary>
    private static string? Check(SymbolRegular symbol, bool filled, HashSet<int> glyphs)
    {
        // A filled icon uses the same name from the filled enum, which has its own code points.
        var expected = filled ? (int)Enum.Parse<SymbolFilled>(symbol.ToString()) : (int)symbol;

        var drawn = GlyphOf(symbol, filled);
        var runes = drawn.EnumerateRunes().ToList();
        if (runes.Count != 1 || runes[0].Value != expected)
        {
            return "reaches the font as " + string.Join(" ", drawn.Select(c => "U+" + ((int)c).ToString("X4"))) +
                   $" instead of U+{expected:X4} (WPF-UI cannot draw this symbol)";
        }

        return glyphs.Contains(expected) ? null : "has no glyph in the " + (filled ? "filled" : "regular") + " icon font";
    }

    /// <summary>The text the SymbolIcon control puts on screen for a symbol.</summary>
    private static string GlyphOf(SymbolRegular symbol, bool filled)
    {
        var glyph = string.Empty;
        var thread = new Thread(() => glyph = new SymbolIcon { Symbol = symbol, Filled = filled }.Glyph);
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return glyph;
    }

    private sealed record Use(string Name, bool Filled, string Where);

    private static List<Use> CollectUses()
    {
        var root = Path.Combine(RepoRoot(), "src");
        var uses = new List<Use>();

        foreach (var file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories).Where(NotBuildOutput))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in XamlTag.Matches(text))
            {
                var line = text.AsSpan(0, match.Index).Count('\n') + 1;
                uses.Add(new Use(match.Groups["name"].Value, XamlFilled.IsMatch(match.Value), $"{Relative(file)}:{line}"));
            }
        }

        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Where(NotBuildOutput))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (Match match in CodeReference.Matches(lines[i]))
                    uses.Add(new Use(match.Groups["name"].Value, match.Groups["kind"].Value == "Filled", $"{Relative(file)}:{i + 1}"));
            }
        }

        return uses;
    }

    private static bool NotBuildOutput(string path) =>
        !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
        !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}");

    private static string Relative(string path) => Path.GetRelativePath(RepoRoot(), path).Replace('\\', '/');

    /// <summary>The code points the named icon font embedded in the WPF-UI assembly holds a glyph for.</summary>
    private static HashSet<int> LoadGlyphMap(string familyFile)
    {
        using var resources = typeof(SymbolIcon).Assembly.GetManifestResourceStream("Wpf.Ui.g.resources")
            ?? throw new InvalidOperationException("Wpf.Ui carries no resource stream any more");
        using var reader = new ResourceReader(resources);

        byte[]? font = null;
        foreach (System.Collections.DictionaryEntry entry in reader)
        {
            if (entry.Key is string key && key.EndsWith(familyFile + ".ttf", StringComparison.OrdinalIgnoreCase) && entry.Value is Stream stream)
            {
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                font = memory.ToArray();
                break;
            }
        }

        Assert.True(font is not null, $"{familyFile}.ttf is not among the Wpf.Ui resources any more");
        return ReadCmap(font!);
    }

    /// <summary>Code points of a TrueType font's Unicode cmap (format 4 and 12 subtables) that map to a real glyph.</summary>
    private static HashSet<int> ReadCmap(byte[] font)
    {
        ushort U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(at));
        short S16(int at) => BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(at));
        uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at));

        var cmap = -1;
        for (int i = 0, count = U16(4); i < count; i++)
        {
            var record = 12 + i * 16;
            if (Encoding.ASCII.GetString(font, record, 4) == "cmap")
                cmap = (int)U32(record + 8);
        }

        Assert.True(cmap >= 0, "the icon font has no cmap table");

        var codes = new HashSet<int>();
        for (int i = 0, count = U16(cmap + 2); i < count; i++)
        {
            var sub = cmap + (int)U32(cmap + 4 + i * 8 + 4);
            switch (U16(sub))
            {
                case 12:
                    for (int g = 0, groups = (int)U32(sub + 12); g < groups; g++)
                    {
                        var at = sub + 16 + g * 12;
                        for (var code = U32(at); code <= U32(at + 4); code++)
                            codes.Add((int)code);
                    }

                    break;

                case 4:
                    var segments = U16(sub + 6) / 2;
                    var ends = sub + 14;
                    var starts = ends + segments * 2 + 2;
                    var deltas = starts + segments * 2;
                    var offsets = deltas + segments * 2;
                    for (var s = 0; s < segments; s++)
                    {
                        for (int code = U16(starts + s * 2), end = U16(ends + s * 2); code <= end && code < 0xFFFF; code++)
                        {
                            var offset = U16(offsets + s * 2);
                            var glyph = offset == 0
                                ? (code + S16(deltas + s * 2)) & 0xFFFF
                                : U16(offsets + s * 2 + offset + (code - U16(starts + s * 2)) * 2);
                            if (glyph != 0)
                                codes.Add(code);
                        }
                    }

                    break;
            }
        }

        return codes;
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
