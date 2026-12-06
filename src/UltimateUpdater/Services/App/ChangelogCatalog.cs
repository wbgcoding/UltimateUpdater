using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.App;

/// <summary>One released version from the changelog: its number, the release date when the heading carries one, and the entry text (Markdown, as written).</summary>
public sealed record ChangelogRelease(Version Version, DateOnly? Date, string Body);

/// <summary>
/// The app's own changelog, read from the <c>CHANGELOG.md</c> embedded at build time (English in every app
/// language). Headings are <c>## [x.y.z] - yyyy-MM-dd</c> or <c>## [x.y.z] - unreleased</c>. A missing or unreadable
/// resource gives an empty list and one warning, never an exception into the UI.
/// </summary>
public static class ChangelogCatalog
{
    private const string ResourceName = "UltimateUpdater.CHANGELOG.md";

    private static readonly Regex Heading = new(
        @"^##\s*\[(?<version>[^\]\r\n]+)\](?:\s*-\s*(?<date>[^\r\n]*?))?\s*$", RegexOptions.Compiled);

#if DEBUG
    private const bool IncludeUnreleasedByDefault = true;
#else
    private const bool IncludeUnreleasedByDefault = false;
#endif

    private static IReadOnlyList<ChangelogRelease>? _loaded;

    /// <summary>Every release in file order (newest first as written), read once. Unreleased entries are kept in Debug builds only.</summary>
    public static IReadOnlyList<ChangelogRelease> Load(LoggingService? logging = null) =>
        _loaded ??= Read(OpenEmbedded, IncludeUnreleasedByDefault, logging);

    /// <summary>All releases with the installed major and minor and a patch up to the installed one, newest first (installed 1.1.1 gives 1.1.1 and 1.1.0).</summary>
    public static IReadOnlyList<ChangelogRelease> SameMinor(Version installed, LoggingService? logging = null) =>
        SameMinor(Load(logging), installed);

    /// <summary>The entry of exactly this version, or null.</summary>
    public static ChangelogRelease? Exact(Version version, LoggingService? logging = null) =>
        Exact(Load(logging), version);

    /// <summary>
    /// One text for the About window: per release a header line (<paramref name="header"/> with version and date, or
    /// <paramref name="headerNoDate"/> without a date), then the entry, a blank line between releases. The order is kept.
    /// </summary>
    public static string FormatReleases(
        IReadOnlyList<ChangelogRelease> releases, string header, string headerNoDate, CultureInfo culture) =>
        string.Join("\n\n", releases.Select(release =>
        {
            var version = release.Version.ToString(3);
            var line = release.Date is { } date
                ? string.Format(culture, header, version, date.ToString("d", culture))
                : string.Format(culture, headerNoDate, version);
            return $"{line}\n{release.Body.Trim()}";
        }));

    internal static ChangelogRelease? Exact(IReadOnlyList<ChangelogRelease> releases, Version version) =>
        releases.FirstOrDefault(release => SameVersion(release.Version, version));

    internal static IReadOnlyList<ChangelogRelease> SameMinor(IReadOnlyList<ChangelogRelease> releases, Version installed) =>
        releases
            .Where(release => release.Version.Major == installed.Major
                && release.Version.Minor == installed.Minor
                && Math.Max(release.Version.Build, 0) <= Math.Max(installed.Build, 0))
            .OrderByDescending(release => release.Version)
            .ToList();

    internal static IReadOnlyList<ChangelogRelease> Read(Func<Stream?> open, bool includeUnreleased, LoggingService? logging)
    {
        try
        {
            using var stream = open();
            if (stream is null)
            {
                logging?.Warn("Changelog resource is missing.");
                return [];
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Parse(reader.ReadToEnd(), includeUnreleased);
        }
        catch (Exception ex)
        {
            logging?.Warn($"Changelog could not be read: {ex.Message}");
            return [];
        }
    }

    internal static IReadOnlyList<ChangelogRelease> Parse(string text, bool includeUnreleased)
    {
        var releases = new List<ChangelogRelease>();
        Version? version = null;
        DateOnly? date = null;
        var unreleased = false;
        var body = new StringBuilder();

        void Flush()
        {
            if (version is not null && (includeUnreleased || !unreleased))
                releases.Add(new ChangelogRelease(version, date, body.ToString().Trim()));

            version = null;
            date = null;
            unreleased = false;
            body.Clear();
        }

        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.StartsWith("## ", StringComparison.Ordinal) || trimmed.StartsWith("##[", StringComparison.Ordinal))
            {
                Flush();
                var match = Heading.Match(trimmed);
                if (match.Success && Version.TryParse(match.Groups["version"].Value, out var parsed))
                {
                    version = parsed;
                    var dateText = match.Groups["date"].Value.Trim();
                    unreleased = dateText.Equals("unreleased", StringComparison.OrdinalIgnoreCase);
                    if (DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                        date = parsedDate;
                }

                continue;
            }

            if (version is not null)
                body.Append(trimmed).Append('\n');
        }

        Flush();
        return releases;
    }

    private static bool SameVersion(Version a, Version b) =>
        a.Major == b.Major && a.Minor == b.Minor && Math.Max(a.Build, 0) == Math.Max(b.Build, 0);

    private static Stream? OpenEmbedded() => typeof(ChangelogCatalog).Assembly.GetManifestResourceStream(ResourceName);
}
