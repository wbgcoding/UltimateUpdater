using System.IO;
using System.Text;

namespace UltimateUpdater.Tests;

public class ChangelogCatalogTests
{
    private const string Fixture = """
        # Changelog

        ## [1.3.0] - unreleased

        ### Updates
        - Not out yet.

        ## [1.2.0] - 2026-11-15

        - Two point zero.

        ## [1.1.2] - 2026-10-30

        - One one two.

        ## [1.1.1] - 2026-10-25

        ### Fixes
        - One one one.

        ## [1.1.0] - 2026-10-23

        - One one zero.
        """;

    [Fact]
    public void Embedded_changelog_parses_every_heading()
    {
        using var stream = typeof(ChangelogCatalog).Assembly.GetManifestResourceStream("UltimateUpdater.CHANGELOG.md");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!, Encoding.UTF8);
        var headings = reader.ReadToEnd().Split('\n')
            .Where(line => line.StartsWith("## [", StringComparison.Ordinal))
            .ToList();
#if DEBUG
        var expected = headings.Count;
#else
        var expected = headings.Count(line => !line.Contains("unreleased", StringComparison.OrdinalIgnoreCase));
#endif

        var releases = ChangelogCatalog.Load();

        Assert.True(expected > 0);
        Assert.Equal(expected, releases.Count);
        Assert.All(releases, release => Assert.False(string.IsNullOrWhiteSpace(release.Body)));
    }

    [Fact]
    public void Same_minor_returns_all_patches_up_to_the_installed_one()
    {
        var releases = ChangelogCatalog.Parse(Fixture, includeUnreleased: false);

        var found = ChangelogCatalog.SameMinor(releases, new Version(1, 1, 1));

        Assert.Equal([new Version(1, 1, 1), new Version(1, 1, 0)], found.Select(release => release.Version));
        Assert.Equal(new DateOnly(2026, 10, 25), found[0].Date);
        Assert.Contains("One one one.", found[0].Body);
        Assert.DoesNotContain("One one two.", found[0].Body);
    }

    [Fact]
    public void Same_minor_of_a_later_patch_lists_newest_first()
    {
        var releases = ChangelogCatalog.Parse(Fixture, includeUnreleased: false);

        var found = ChangelogCatalog.SameMinor(releases, new Version(1, 1, 5));

        Assert.Equal([new Version(1, 1, 2), new Version(1, 1, 1), new Version(1, 1, 0)], found.Select(release => release.Version));
    }

    [Fact]
    public void Unreleased_is_hidden_in_release_builds()
    {
        var hidden = ChangelogCatalog.Parse(Fixture, includeUnreleased: false);
        var shown = ChangelogCatalog.Parse(Fixture, includeUnreleased: true);

        Assert.DoesNotContain(hidden, release => release.Version == new Version(1, 3, 0));
        var unreleased = Assert.Single(shown, release => release.Version == new Version(1, 3, 0));
        Assert.Null(unreleased.Date);
        Assert.Equal(hidden.Count + 1, shown.Count);
    }

    [Fact]
    public void Broken_resource_gives_an_empty_list()
    {
        Assert.Empty(ChangelogCatalog.Read(() => null, includeUnreleased: true, logging: null));
        Assert.Empty(ChangelogCatalog.Read(() => throw new IOException("gone"), includeUnreleased: true, logging: null));
        Assert.Empty(ChangelogCatalog.Read(
            () => new MemoryStream(Encoding.UTF8.GetBytes("no headings here\n## [not a version] - 2026-01-01\n")),
            includeUnreleased: true, logging: null));
    }

    [Fact]
    public void About_text_lists_newest_first_with_headers()
    {
        var releases = ChangelogCatalog.Parse(Fixture, includeUnreleased: true);
        var minor = ChangelogCatalog.SameMinor(releases, new Version(1, 1, 2));

        var text = ChangelogCatalog.FormatReleases(
            minor, "Version {0} ({1})", "Version {0}", System.Globalization.CultureInfo.GetCultureInfo("de-DE"));

        var first = text.IndexOf("Version 1.1.2 (30.10.2026)", StringComparison.Ordinal);
        var second = text.IndexOf("Version 1.1.1 (25.10.2026)", StringComparison.Ordinal);
        var third = text.IndexOf("Version 1.1.0 (23.10.2026)", StringComparison.Ordinal);
        Assert.True(first == 0 && second > first && third > second, text);
        Assert.Contains("One one two.\n\nVersion 1.1.1", text);
        Assert.DoesNotContain("Two point zero.", text);
    }

    [Fact]
    public void About_text_header_without_a_date_has_no_brackets()
    {
        var releases = ChangelogCatalog.Parse(Fixture, includeUnreleased: true);
        var minor = ChangelogCatalog.SameMinor(releases, new Version(1, 3, 0));

        var text = ChangelogCatalog.FormatReleases(
            minor, "Version {0} ({1})", "Version {0}", System.Globalization.CultureInfo.InvariantCulture);

        Assert.StartsWith("Version 1.3.0\n", text);
        Assert.DoesNotContain("(", text.Split('\n')[0]);
    }

    [Fact]
    public void Exact_finds_one_version()
    {
        var releases = ChangelogCatalog.Parse(Fixture, includeUnreleased: false);

        Assert.Contains("Two point zero.", ChangelogCatalog.Exact(releases, new Version(1, 2, 0))!.Body);
        Assert.Contains("One one two.", ChangelogCatalog.Exact(releases, new Version(1, 1, 2, 0))!.Body);
        Assert.Null(ChangelogCatalog.Exact(releases, new Version(1, 1, 3)));
    }
}
