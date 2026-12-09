using System.Text.Json;

namespace UltimateUpdater.Services.Sources.Shared;

public static partial class PackageMetadataParsers
{
    /// <summary>
    /// The enrichment and tarball URL out of the raw facts the streaming reader collected: the date is
    /// parsed leniently, every URL passes the http(s) gate, an unusable field simply stays unknown.
    /// </summary>
    internal static (UpdateEnrichment Enrichment, string? TarballUrl) FromNpmPackument(NpmPackumentFacts facts) =>
        (new UpdateEnrichment(ParseDate(facts.PublishedText), facts.UnpackedSize, NpmProjectUrl(facts.Homepage, facts.RepositoryUrl)),
            UrlSafety.SafeHttpUrl(facts.Tarball));

    /// <summary>
    /// npm `GET /{name}/latest` (the one version manifest the `latest` tag points at) → its `version`. A
    /// few kilobytes, where the full packument of npm itself is tens of megabytes. Used where nothing
    /// already knows a target version to compare against (Volta's package-manager tools, which, unlike
    /// npm/pnpm's own CLI, never report "outdated" themselves).
    /// </summary>
    public static string? ParseNpmManifestVersion(string json)
    {
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return null;

        using (document)
        {
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("version", out var version) &&
                version.ValueKind == JsonValueKind.String &&
                version.GetString() is { Length: > 0 } value
                ? value
                : null;
        }
    }

    /// <summary>npm homepage, or the repository URL, normalised to an http(s) link.</summary>
    private static string? NpmProjectUrl(string? homepageText, string? repositoryUrlText)
    {
        if (UrlSafety.SafeHttpUrl(homepageText) is { } homepage)
            return homepage;

        // repository URLs are often "git+https://…​.git", trim the git prefix/suffix
        var raw = repositoryUrlText?.Replace("git+", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (raw is not null && raw.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            raw = raw[..^4];
        return UrlSafety.SafeHttpUrl(raw);
    }

    /// <summary>
    /// A NuGet registration leaf → false when the version is unlisted (withdrawn from the feed: `dotnet tool
    /// update` does not install it), by the leaf's own `listed` flag or its 1900 publish sentinel. A leaf that
    /// says nothing about it, or is not a leaf at all, counts as listed: only a clear "unlisted" hides a version.
    /// </summary>
    public static bool ParseNuGetListed(string json)
    {
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return true;

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return true;

            var scopes = root.TryGetProperty("catalogEntry", out var entry) && entry.ValueKind == JsonValueKind.Object
                ? new[] { root, entry }
                : new[] { root };

            foreach (var scope in scopes)
            {
                if (scope.TryGetProperty("listed", out var listed) && listed.ValueKind == JsonValueKind.False)
                    return false;

                if (ReadDate(scope, "published") is { Year: <= 1901 })
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// A NuGet registration leaf (`registration5-semver1/{id}/{version}.json`) → the package's publish
    /// date. NuGet marks an unlisted package with the sentinel year 1900, which is treated as "unknown".
    /// </summary>
    public static UpdateEnrichment ParseNuGetPublished(string json)
    {
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return default;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return default;

            // the leaf inlines a catalogEntry object carrying "published"; fall back to a top-level one
            var hasEntry = document.RootElement.TryGetProperty("catalogEntry", out var entry)
                && entry.ValueKind == JsonValueKind.Object;
            var published = hasEntry ? ReadDate(entry, "published") : ReadDate(document.RootElement, "published");
            var releaseNotes = hasEntry ? GetStringOrNull(entry, "releaseNotes") : null;

            return new UpdateEnrichment(
                published is { Year: > 1901 } ? published : null, null,
                ChangelogBody: string.IsNullOrWhiteSpace(releaseNotes) ? null : releaseNotes);
        }
    }

    /// <summary>
    /// A Chocolatey community-feed OData entry (`.../api/v2/Packages(Id='x',Version='y')`) → publish date
    /// and package size, read namespace-agnostically from the Atom XML so a feed namespace change does
    /// not break it. Any malformed field simply stays unknown.
    /// </summary>
    public static UpdateEnrichment ParseChocolateyODataMeta(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return default;

        try
        {
            var root = System.Xml.Linq.XDocument.Parse(xml).Root;
            if (root is null)
                return default;

            DateTimeOffset? published = null;
            long? size = null;
            string? releaseNotes = null;

            foreach (var element in root.Descendants())
            {
                if (element.Name.LocalName.Equals("Published", StringComparison.OrdinalIgnoreCase)
                    && ParseDate(element.Value) is { Year: > 1901 } date)
                {
                    published = date;
                }
                else if (element.Name.LocalName.Equals("PackageSize", StringComparison.OrdinalIgnoreCase)
                    && long.TryParse(element.Value, out var bytes) && bytes > 0)
                {
                    size = bytes;
                }
                else if (element.Name.LocalName.Equals("ReleaseNotes", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(element.Value))
                {
                    releaseNotes = element.Value;
                }
            }

            return new UpdateEnrichment(published, size, ChangelogBody: releaseNotes);
        }
        catch (System.Xml.XmlException)
        {
            return default;
        }
    }

}
