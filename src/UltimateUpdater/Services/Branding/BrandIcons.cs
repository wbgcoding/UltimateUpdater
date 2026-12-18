using System.Collections.Concurrent;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace UltimateUpdater.Services.Branding;

/// <summary>A bundled brand mark together with the colour its owner publishes for it.</summary>
internal sealed record BrandMark(Geometry Geometry, Color Color)
{
    /// <summary>
    /// WCAG minimum for a graphical object (not text): a mark below this against its tile reads as a
    /// smudge, which is what a black logo on a dark tile or a pale one on a light tile would be.
    /// </summary>
    internal const double MinimumContrast = 3.0;

    /// <summary>How far a brand colour may be deepened or lightened to become legible and still be itself.</summary>
    private const double MaximumShift = 0.35;

    /// <summary>A brand colour with less spread between its channels than this is grey for all purposes.</summary>
    private const int MinimumChroma = 0x28;

    /// <summary>True when the brand colour stands out from the tile it is drawn on.</summary>
    internal static bool IsLegibleOn(Color mark, Color tile) =>
        AccentPalette.Contrast(mark, tile) >= MinimumContrast;

    /// <summary>
    /// The colour to draw a mark in on <paramref name="tile"/>: the brand colour itself, or, where that
    /// is too faint, the same hue deepened (on a light tile) or lightened (on a dark one) just far enough
    /// to read, so orange stays orange in the light theme. Null when no such shade exists or the brand has
    /// no hue to keep (black, near-black, white): the caller then uses the theme's text colour.
    /// </summary>
    internal static Color? LegibleOn(Color mark, Color tile)
    {
        if (IsLegibleOn(mark, tile))
            return mark;

        if (Math.Max(mark.R, Math.Max(mark.G, mark.B)) - Math.Min(mark.R, Math.Min(mark.G, mark.B)) < MinimumChroma)
            return null;

        var towardsDark = AccentPalette.Luminance(tile) > 0.5;
        for (var shift = 0.05; shift <= MaximumShift + 0.001; shift += 0.05)
        {
            var shifted = AccentPalette.Shift(mark, towardsDark ? -shift : shift);
            if (IsLegibleOn(shifted, tile))
                return shifted;
        }

        return null;
    }

    /// <summary>The colour that results from <paramref name="top"/> painted over an opaque <paramref
    /// name="below"/>.</summary>
    internal static Color Composite(Color top, Color below)
    {
        var alpha = top.A / 255.0;
        byte Channel(byte over, byte under) => (byte)Math.Round((over * alpha) + (under * (1 - alpha)));
        return Color.FromRgb(Channel(top.R, below.R), Channel(top.G, below.G), Channel(top.B, below.B));
    }
}

/// <summary>
/// Bundled brand marks, used only when the row has no icon of its own. They exist mainly for package
/// manager rows: an npm or pip package has no installed application to take an icon from. An icon
/// extracted from the installed program always wins. Matching is by an explicit table, never by
/// similarity: the wrong company's mark on a row is worse than none. Licensing: NOTICE-brand-icons.md.
/// </summary>
internal static class BrandIcons
{
    private static readonly ConcurrentDictionary<string, BrandMark?> Cache = new(StringComparer.Ordinal);

    /// <summary>Number of resolved marks held; only real marks are cached.</summary>
    internal static int CachedMarkCount => Cache.Count;

    /// <summary>Names that do not already equal their slug. Keys are normalised, as lookups are.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["battlenet"] = "battledotnet",
        ["blizzardbattlenet"] = "battledotnet",
        ["chrome"] = "googlechrome",
        ["dotnettool"] = "dotnet",
        ["eaapp"] = "ea",
        ["epic"] = "epicgames",
        ["epicgameslauncher"] = "epicgames",
        ["gog"] = "gogdotcom",
        ["goggalaxy"] = "gogdotcom",
        ["golang"] = "go",
        ["intellij"] = "intellijidea",
        ["java"] = "openjdk",
        ["jdk"] = "openjdk",
        ["node"] = "nodedotjs",
        ["nodejs"] = "nodedotjs",
        ["notepadpp"] = "notepadplusplus",
        ["obs"] = "obsstudio",
        ["origin"] = "ea",
        ["postgres"] = "postgresql",
        ["python3"] = "python",
        ["riot"] = "riotgames",
        ["riotclient"] = "riotgames",
        ["rustup"] = "rust",
        ["rockstar"] = "rockstargames",
        ["torbrowserbundle"] = "torbrowser",
        ["ubisoftconnect"] = "ubisoft",
        ["vlc"] = "vlcmediaplayer",
        ["vue"] = "vuedotjs",
    };

    /// <summary>
    /// Sources whose rows are libraries or tools a package manager installs, not applications. They have no
    /// program of their own, so an icon found by name (Uninstall entry, Start menu, PATH) can only belong to
    /// something unrelated: pip's "google-auth" is not the Google app. These rows never look for an icon on
    /// disk and wear the language or ecosystem mark. Chocolatey, Scoop and mise are absent on purpose: their
    /// packages are mostly applications with an icon of their own.
    /// </summary>
    private static readonly Dictionary<string, string> LibrarySources = new(StringComparer.Ordinal)
    {
        ["composer"] = "composer",
        ["dotnet-tool"] = "dotnet",
        ["gem"] = "ruby",
        ["gh-extension"] = "github",
        ["npm"] = "npm",
        ["pip"] = "python",
        ["pipx"] = "python",
        ["pnpm"] = "pnpm",
        ["uv-tool"] = "uv",
        // vcpkg and psgallery have no mark upstream; they still never borrow an application's icon.
        ["psgallery"] = "",
        ["vcpkg"] = "",
    };

    /// <summary>True when the source's rows are libraries or package-manager tools that must never be matched
    /// against installed applications.</summary>
    public static bool IsLibrarySource(string? sourceId) =>
        !string.IsNullOrEmpty(sourceId) && LibrarySources.ContainsKey(sourceId);

    /// <summary>
    /// Sources where the whole source gives the row its mark: a launcher row is the launcher, a library row a
    /// package of its ecosystem. Application package managers are absent on purpose: every Chocolatey package
    /// would otherwise wear Chocolatey's logo, which the source pill already says.
    /// </summary>
    private static readonly Dictionary<string, string> BySource = new(StringComparer.Ordinal)
    {
        ["battlenet"] = "battledotnet",
        ["ea"] = "ea",
        ["epic"] = "epicgames",
        ["gog"] = "gogdotcom",
        ["riot"] = "riotgames",
        ["rockstar"] = "rockstargames",
        ["steam"] = "steam",
        ["ubisoft"] = "ubisoft",
    };

    /// <summary>
    /// The browsers of the cleanup window, by their catalogue id to the mark's slug. Spelled out rather than found by
    /// name: Opera GX wears Opera's mark on purpose, and Edge has no entry because no bundled mark exists for it (its
    /// tile shows a plain globe). An id missing here gets no mark.
    /// </summary>
    private static readonly Dictionary<string, string> ByBrowser = new(StringComparer.Ordinal)
    {
        ["brave"] = "brave",
        ["chrome"] = "googlechrome",
        ["firefox"] = "firefox",
        ["opera"] = "opera",
        ["operagx"] = "opera",
        ["vivaldi"] = "vivaldi",
    };

    /// <summary>The mark of a cleanup-window browser (see <see cref="ByBrowser"/>), null where none is bundled.</summary>
    public static BrandMark? ForBrowser(string browserId) =>
        ByBrowser.TryGetValue(browserId, out var slug) ? Lookup(slug, useAliases: false) : null;

    /// <summary>Words that identify the maker rather than the product.</summary>
    private static readonly string[] VendorWords =
        ["mozilla", "google", "microsoft", "oracle", "apache", "jetbrains", "valve", "gnu", "the"];

    /// <summary>The mark and the brand's own colour for a row, found together so they can never disagree.</summary>
    public static BrandMark? Resolve(string? name, string? sourceId, string? itemId)
    {
        // The alias table maps application names to their maker's mark; a library package that merely
        // shares such a name (npm "riot", pip "java") is not that application and gets an exact slug only.
        var useAliases = !IsLibrarySource(sourceId);
        foreach (var candidate in Candidates(name, sourceId, itemId))
        {
            if (Lookup(candidate, useAliases) is { } mark)
                return mark;
        }

        return null;
    }

    private static IEnumerable<string> Candidates(string? name, string? sourceId, string? itemId)
    {
        if (!string.IsNullOrWhiteSpace(itemId))
        {
            // winget ids are Publisher.Product, and the product half is the recognisable one
            yield return TextNormalization.AlphanumericLower(itemId[(itemId.LastIndexOf('.') + 1)..]);
            yield return TextNormalization.AlphanumericLower(itemId);
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            yield return TextNormalization.AlphanumericLower(name);

            var words = Words(name);
            yield return TextNormalization.AlphanumericLower(string.Concat(WithoutVendor(words)));
            yield return TextNormalization.AlphanumericLower(string.Concat(WithoutVersion(WithoutVendor(words))));
        }

        if (!string.IsNullOrWhiteSpace(sourceId))
        {
            if (BySource.TryGetValue(sourceId, out var bySource))
                yield return bySource;
            else if (LibrarySources.TryGetValue(sourceId, out var byLibrary) && byLibrary.Length > 0)
                yield return byLibrary;
        }
    }

    private static BrandMark? Lookup(string key, bool useAliases)
    {
        if (string.IsNullOrEmpty(key))
            return null;

        // A miss never touches the cache: the keys come from free row names, so remembering every miss would
        // grow the dictionary with each distinct name seen, while a miss costs two dictionary lookups anyway.
        var slug = useAliases ? Aliases.GetValueOrDefault(key, key) : key;
        if (!BrandIconData.Paths.ContainsKey(slug) || !BrandIconData.Colors.ContainsKey(slug))
            return null;

        return Cache.GetOrAdd(slug, static markSlug =>
        {
            var data = BrandIconData.Paths[markSlug];
            var hex = BrandIconData.Colors[markSlug];
            var geometry = Geometry.Parse(data);
            geometry.Freeze();   // crosses to the UI thread and is shared by every row that matches
            return new BrandMark(geometry, (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        });
    }

    private static string[] Words(string value) =>
        value.Split([' ', '\t', '-', '_'], StringSplitOptions.RemoveEmptyEntries);

    private static IEnumerable<string> WithoutVendor(string[] words) =>
        words.Length > 1 && VendorWords.Contains(words[0].ToLowerInvariant())
            ? words.Skip(1)
            : words;

    /// <summary>"Firefox 129.0.1" is still Firefox; a trailing version must not defeat the match.</summary>
    private static IEnumerable<string> WithoutVersion(IEnumerable<string> words) =>
        words.Where(word => !IsVersion(word));

    private static bool IsVersion(string word) =>
        char.IsDigit(word[0]) || (word.Length > 1 && word[0] is 'v' or 'V' && char.IsDigit(word[1]));

}
