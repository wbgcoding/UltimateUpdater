using System.Globalization;
using System.Text.Json;

namespace UltimateUpdater.Services.Sources.Shared;

/// <summary>
/// Pure text→data parsers for the public package-registry responses used by the background enrichment
/// pass (release date and download size for an already-found update). No I/O here, so every one is
/// directly unit-testable, and all of them tolerate garbage: a malformed or missing field yields an
/// empty result, never an exception (SECURITY.md, registry responses are hostile input).
/// </summary>
public static partial class PackageMetadataParsers
{
    /// <summary>A plain name field if it carries one, else the name portion of its "…_email" sibling
    /// when that one is in "Name &lt;email&gt;" form; a sibling holding only a bare address returns null.</summary>
    private static string? NameOrEmailSender(JsonElement info, string nameField, string emailField)
    {
        if (GetStringOrNull(info, nameField) is { Length: > 0 } name)
            return name;

        if (GetStringOrNull(info, emailField) is not { Length: > 0 } combined)
            return null;

        var angle = combined.IndexOf('<');
        if (angle < 0)
            return null; // a bare address with no name ahead of it

        var candidate = combined[..angle].Trim(' ', '"');
        return candidate.Length > 0 ? candidate : null;
    }

    /// <summary>The owner segment of a github.com/gitlab.com URL among the project's declared links
    /// (project_urls, falling back to home_page), tried in that order and stopping at the first match.</summary>
    private static string? ProjectUrlOwner(JsonElement info)
    {
        if (info.TryGetProperty("project_urls", out var urls) && urls.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in urls.EnumerateObject())
            {
                if (RepoOwner(GetStringOrNull(property.Value)) is { } owner)
                    return owner;
            }
        }

        return RepoOwner(GetStringOrNull(info, "home_page"));
    }

    /// <summary>The first path segment of a github.com or gitlab.com repository URL, whatever segment
    /// count follows it (gitlab.com allows nested groups; github.com never has more than owner/repo, but a
    /// stricter check here would just mean fewer packages get a publisher for no real benefit).
    /// Internal rather than private: <see cref="PackageManagers.PipDistInfoMetadata"/> reuses
    /// this same owner-extraction rule for the offline, dist-info-METADATA fallback, so a package looks
    /// the same whether its publisher came from PyPI's JSON or from disk.</summary>
    internal static string? RepoOwner(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return null;

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return null;

        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Host, "gitlab.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var owner = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrEmpty(owner) ? null : owner;
    }

    /// <summary>
    /// GitHub `GET /repos/{owner}/{repo}/releases/latest` → the tag (leading "v" trimmed, GitHub's own
    /// convention), when it was published, the largest release asset's size (there is no single
    /// "package size", the source only reports one asset was bigger, which is the best available
    /// proxy), and the release's own page as the project link.
    /// </summary>
    public static UpdateEnrichment ParseGitHubLatestRelease(string json)
    {
        var release = GitHubReleaseParsers.ParseLatestRelease(json);

        // An unparseable body yields a default release, whose asset list is null.
        long? size = (release.Assets ?? []).Where(asset => asset.Size > 0).Select(asset => asset.Size).Max();
        var projectUrl = UrlSafety.SafeHttpUrl(release.HtmlUrl);
        var version = string.IsNullOrWhiteSpace(release.Version) ? null : release.Version;

        return version is null && release.PublishDate is null && size is null && projectUrl is null
            ? default
            : new UpdateEnrichment(release.PublishDate, size, projectUrl, version);
    }

    /// <summary>
    /// RubyGems `GET /api/v1/versions/{gem}.json` → the array of published versions; matched by
    /// <c>number</c>. The API reports no size for a version, verified live, so the
    /// caller HEADs rubygems.org's own well-known download URL separately for that.
    /// </summary>
    public static DateTimeOffset? ParseRubyGemsVersionDate(string json, string version)
    {
        if (string.IsNullOrWhiteSpace(version) || !JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return null;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    continue;

                var number = GetStringOrNull(entry, "number");
                if (string.Equals(number, version, StringComparison.OrdinalIgnoreCase))
                    return ReadDate(entry, "created_at");
            }

            return null;
        }
    }

    /// <summary>
    /// Packagist `GET /p2/{vendor}/{package}.json` → the package's version list; matched by version
    /// with a leading "v" trimmed on both sides (a common git-tag convention Composer's own version
    /// strings do not always carry). Publish time and the distributable's own URL, HEAD'd separately
    /// for size, since this endpoint reports none, come from the same matched entry.
    /// </summary>
    public static (DateTimeOffset? PublishDate, string? DownloadUrl) ParsePackagistVersion(
        string json, string packageName, string version)
    {
        if (string.IsNullOrWhiteSpace(packageName) || string.IsNullOrWhiteSpace(version) ||
            !JsonElementHelpers.TryParseJson(json, out var document) || document is null)
        {
            return (null, null);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("packages", out var packages) ||
                packages.ValueKind != JsonValueKind.Object ||
                !packages.TryGetProperty(packageName, out var versions) ||
                versions.ValueKind != JsonValueKind.Array)
            {
                return (null, null);
            }

            var trimmedTarget = version.TrimStart('v', 'V');

            foreach (var entry in versions.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    continue;

                var entryVersion = GetStringOrNull(entry, "version")?.TrimStart('v', 'V');
                var normalized = GetStringOrNull(entry, "version_normalized");

                // The normalized form is compared against the target padded the same way, NOT by prefix:
                // a bare StartsWith let the target "1.2" match "1.20.0.0", and the first match wins, so
                // another release's date and download URL could be attached to the row.
                var matches = string.Equals(entryVersion, trimmedTarget, StringComparison.OrdinalIgnoreCase)
                    || MatchesNormalizedComposerVersion(normalized, trimmedTarget);

                if (!matches)
                    continue;

                var publishDate = ReadDate(entry, "time");
                var downloadUrl = entry.TryGetProperty("dist", out var dist) && dist.ValueKind == JsonValueKind.Object
                    ? UrlSafety.SafeHttpUrl(GetStringOrNull(dist, "url"))
                    : null;

                return (publishDate, downloadUrl);
            }

            return (null, null);
        }
    }

    /// <summary>
    /// Whether Packagist's <c>version_normalized</c> is this exact version. Composer normalizes to four
    /// numeric components, so "1.2" is stored as "1.2.0.0", the target is padded the same way and then
    /// compared whole, with an optional stability suffix ("-beta") allowed after it.
    /// </summary>
    private static bool MatchesNormalizedComposerVersion(string? normalized, string target)
    {
        if (string.IsNullOrEmpty(normalized) || string.IsNullOrEmpty(target))
            return false;

        var suffixStart = target.IndexOf('-');
        var core = suffixStart < 0 ? target : target[..suffixStart];
        var suffix = suffixStart < 0 ? string.Empty : target[suffixStart..];

        var parts = core.Split('.');
        if (parts.Length > 4)
            return false;

        var padded = string.Join('.', parts.Concat(Enumerable.Repeat("0", 4 - parts.Length))) + suffix;

        return string.Equals(normalized, padded, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Scoop's manifest for an installed app (`scoop cat {id}`), plain JSON, never locale-dependent
    /// text. Picks the download URL for the running architecture, falling back through the others; a
    /// simple manifest with no per-architecture block keeps one top-level "url" instead, read the same
    /// way. A manifest whose "url" is a multi-file array (rare) is left alone rather than guessed at.
    /// </summary>
    public static string? ParseScoopManifestDownloadUrl(string json, bool preferArm64)
    {
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return null;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            if (document.RootElement.TryGetProperty("architecture", out var architecture) &&
                architecture.ValueKind == JsonValueKind.Object)
            {
                var order = preferArm64
                    ? new[] { "arm64", "64bit", "32bit" }
                    : new[] { "64bit", "32bit", "arm64" };

                foreach (var key in order)
                {
                    if (architecture.TryGetProperty(key, out var arch) && arch.ValueKind == JsonValueKind.Object &&
                        UrlSafety.SafeHttpUrl(GetStringOrNull(arch, "url")) is { } archUrl)
                    {
                        return archUrl;
                    }
                }
            }

            return UrlSafety.SafeHttpUrl(GetStringOrNull(document.RootElement, "url"));
        }
    }

    /// <summary>
    /// Scoop's manifest for an installed app (`scoop cat {id}`), the "homepage" field, when the manifest
    /// declares one (most do). Scoop itself has no per-version changelog concept, so this is the best
    /// "what is this / what changed" link available for a Scoop row.
    /// </summary>
    public static string? ParseScoopManifestHomepage(string json)
    {
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return null;

        using (document)
        {
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? UrlSafety.SafeHttpUrl(GetStringOrNull(document.RootElement, "homepage"))
                : null;
        }
    }

    /// <summary>
    /// rustup's channel manifest (`https://static.rust-lang.org/dist/channel-rust-{channel}.toml`), only
    /// the top-level <c>date = "YYYY-MM-DD"</c> line, matched before any <c>[section]</c> header so a
    /// same-named field nested under a package/target table is never mistaken for it. No TOML parser for
    /// this one scalar. Per-target archive URLs need the installed host triple to pick the right one and
    /// are not attempted: a wrong guess would be worse than no size at all.
    /// </summary>
    public static DateTimeOffset? ParseRustupChannelDate(string toml)
    {
        if (string.IsNullOrWhiteSpace(toml))
            return null;

        foreach (var rawLine in toml.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            // TOML sections start the per-package/per-target tables; the manifest-wide date only ever
            // appears before the first one.
            if (line.StartsWith('['))
                break;

            if (!line.StartsWith("date", StringComparison.Ordinal))
                continue;

            var equals = line.IndexOf('=');
            if (equals < 0 || line[..equals].Trim() != "date")
                continue;

            var value = line[(equals + 1)..].Trim().Trim('"');
            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                return date;
        }

        return null;
    }

    private static string? GetStringOrNull(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? GetStringOrNull(value) : null;

    // A registry response is hostile input: a field documented as a string can arrive as null, a number,
    // or an object (real-world PyPI/npm inconsistencies). JsonElement.GetString() throws on anything but
    // String/Null, so every call site routes through here instead of calling it directly.
    private static string? GetStringOrNull(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? ReadDate(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? ParseDate(value.GetString())
            : null;

    private static DateTimeOffset? ParseDate(string? text) =>
        !string.IsNullOrWhiteSpace(text) &&
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
}
