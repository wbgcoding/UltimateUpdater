using System.Text.Json;

namespace UltimateUpdater.Services.Sources.Shared;

public static partial class PackageMetadataParsers
{
    /// <summary>
    /// PyPI `GET /pypi/{name}/{version}/json` → the "urls" array of distribution files. The publish
    /// date is the earliest upload among them; the size is the largest file (the wheel, typically),
    /// which is what actually comes down on an upgrade.
    /// </summary>
    public static UpdateEnrichment ParsePyPiRelease(string json)
    {
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return default;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("urls", out var urls) ||
                urls.ValueKind != JsonValueKind.Array)
            {
                return default;
            }

            DateTimeOffset? earliest = null;

            foreach (var file in urls.EnumerateArray())
            {
                if (file.ValueKind != JsonValueKind.Object)
                    continue;

                var uploaded = ReadDate(file, "upload_time_iso_8601") ?? ReadDate(file, "upload_time");
                if (uploaded is { } date && (earliest is null || date < earliest))
                    earliest = date;
            }

            return new UpdateEnrichment(
                earliest, PickPyPiSize(urls.EnumerateArray()), PyPiProjectUrl(document.RootElement),
                ChangelogUrl: PyPiChangelogUrl(document.RootElement),
                Publisher: PyPiPublisher(document.RootElement));
        }
    }

    /// <summary>
    /// The row's publisher for a pip package: PyPI's own "info.author", else "info.maintainer", else the
    /// owner of a github.com/gitlab.com link among its project URLs (the closest thing to a vendor name a
    /// registry package reliably has). Modern packaging metadata (a pyproject.toml "authors" table) often
    /// leaves the classic author/maintainer fields blank and folds the name into "author_email"/
    /// "maintainer_email" instead, as RFC 5322's "Name &lt;email&gt;" form, so both are tried; a bare
    /// email with no name gives nothing usable and falls through to the next source rather than showing
    /// an address as though it were a vendor. No caller-visible shortening happens here, that is a
    /// display concern (<see cref="PublisherShortener"/>), this returns the fact as PyPI states it.
    /// </summary>
    private static string? PyPiPublisher(JsonElement root)
    {
        if (!root.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object)
            return null;

        return NameOrEmailSender(info, "author", "author_email")
            ?? NameOrEmailSender(info, "maintainer", "maintainer_email")
            ?? ProjectUrlOwner(info);
    }

    /// <summary>
    /// The best "learn more" link from a PyPI response: a changelog/release-notes URL if the project
    /// declares one, else its homepage. Only http(s) links are returned, the row hands this to the
    /// shell, so anything else (a file:/mailto: URL) is refused (SECURITY.md).
    /// </summary>
    private static string? PyPiProjectUrl(JsonElement root)
    {
        if (!root.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object)
            return null;

        if (info.TryGetProperty("project_urls", out var urls) && urls.ValueKind == JsonValueKind.Object)
        {
            // prefer the most useful label, then any homepage-ish one
            foreach (var wanted in new[] { "changelog", "changes", "release", "documentation", "homepage", "home" })
            {
                foreach (var property in urls.EnumerateObject())
                {
                    if (property.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) &&
                        UrlSafety.SafeHttpUrl(GetStringOrNull(property.Value)) is { } url)
                    {
                        return url;
                    }
                }
            }
        }

        return UrlSafety.SafeHttpUrl(info.TryGetProperty("home_page", out var home) ? GetStringOrNull(home) : null)
            ?? UrlSafety.SafeHttpUrl(info.TryGetProperty("package_url", out var pkg) ? GetStringOrNull(pkg) : null);
    }

    /// <summary>
    /// A real changelog/release-notes link only, unlike <see cref="PyPiProjectUrl"/>, this does NOT fall
    /// back to a homepage: that fallback already drives the row's separate "info link" button
    /// (<c>UpdateRowViewModel.EnrichedProjectUrl</c>), and pointing the changelog button at the exact same
    /// URL would be a second button for the same destination. Null when the project declares no
    /// changelog-specific link, which is common and not an error.
    /// </summary>
    private static string? PyPiChangelogUrl(JsonElement root)
    {
        if (!root.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object ||
            !info.TryGetProperty("project_urls", out var urls) || urls.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var wanted in new[] { "changelog", "changes", "release notes", "whatsnew", "news" })
        {
            foreach (var property in urls.EnumerateObject())
            {
                if (property.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) &&
                    UrlSafety.SafeHttpUrl(GetStringOrNull(property.Value)) is { } url)
                {
                    return url;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The download size that belongs to what this machine would actually install: the largest wheel built
    /// for this machine's Windows platform tag, else the largest platform independent ("any") wheel, else
    /// the source distribution, else nothing. A release lists one file per platform and Python version, so
    /// "the largest file" or "the last wheel" can be a Linux or macOS build. The platform tag is the last
    /// dash separated part of the wheel file name (compressed tags are dot separated).
    /// </summary>
    private static long? PickPyPiSize(IEnumerable<JsonElement> files)
    {
        var wantedTag = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture
            == System.Runtime.InteropServices.Architecture.Arm64
            ? "win_arm64"
            : "win_amd64";

        long matching = 0;
        long universal = 0;
        long sdist = 0;

        foreach (var file in files)
        {
            if (file.ValueKind != JsonValueKind.Object ||
                !file.TryGetProperty("size", out var sizeProperty) ||
                sizeProperty.ValueKind != JsonValueKind.Number ||
                !sizeProperty.TryGetInt64(out var bytes) || bytes <= 0)
            {
                continue;
            }

            var packageType = GetStringOrNull(file, "packagetype");
            if (string.Equals(packageType, "sdist", StringComparison.OrdinalIgnoreCase))
            {
                sdist = Math.Max(sdist, bytes);
                continue;
            }

            if (!string.Equals(packageType, "bdist_wheel", StringComparison.OrdinalIgnoreCase) ||
                GetStringOrNull(file, "filename") is not { } filename ||
                !filename.EndsWith(".whl", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var stem = filename[..^".whl".Length];
            var tags = stem[(stem.LastIndexOf('-') + 1)..].Split('.');

            if (tags.Contains(wantedTag, StringComparer.OrdinalIgnoreCase))
                matching = Math.Max(matching, bytes);
            else if (tags.Contains("any", StringComparer.OrdinalIgnoreCase))
                universal = Math.Max(universal, bytes);
        }

        return matching > 0 ? matching : universal > 0 ? universal : sdist > 0 ? sdist : null;
    }

    /// <summary>
    /// PyPI `GET /pypi/{name}/json` (no version in the path), used for pipx, whose own listing never
    /// reports a target version at all. <c>info.version</c> is the newest release; the publish date is
    /// the LATEST upload among that version's files (unlike <see cref="ParsePyPiRelease"/>, which reads
    /// the earliest for an already-known version, here there is only one version to look at, and a
    /// wheel/sdist pair can differ by seconds, so the later one is "when this release actually finished
    /// shipping"). Size follows <see cref="PickPyPiSize"/>: the wheel this machine would install.
    /// </summary>
    public static UpdateEnrichment ParsePyPiLatest(string json)
    {
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return default;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("info", out var info) ||
                info.ValueKind != JsonValueKind.Object ||
                !info.TryGetProperty("version", out var versionProperty) ||
                versionProperty.ValueKind != JsonValueKind.String)
            {
                return default;
            }

            var version = versionProperty.GetString();
            if (string.IsNullOrWhiteSpace(version))
                return default;

            DateTimeOffset? latestUpload = null;
            long? size = null;

            if (document.RootElement.TryGetProperty("releases", out var releases) &&
                releases.ValueKind == JsonValueKind.Object &&
                releases.TryGetProperty(version, out var files) &&
                files.ValueKind == JsonValueKind.Array)
            {
                foreach (var file in files.EnumerateArray())
                {
                    if (file.ValueKind != JsonValueKind.Object)
                        continue;

                    var uploaded = ReadDate(file, "upload_time_iso_8601") ?? ReadDate(file, "upload_time");
                    if (uploaded is { } date && (latestUpload is null || date > latestUpload))
                        latestUpload = date;
                }

                size = PickPyPiSize(files.EnumerateArray());
            }

            return new UpdateEnrichment(
                latestUpload, size, PyPiProjectUrl(document.RootElement), version,
                ChangelogUrl: PyPiChangelogUrl(document.RootElement));
        }
    }

}
