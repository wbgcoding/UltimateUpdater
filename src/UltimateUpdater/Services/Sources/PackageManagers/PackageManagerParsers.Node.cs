using System.Text.Json;

namespace UltimateUpdater.Services.Sources.PackageManagers;

public static partial class PackageManagerParsers
{
    /// <summary>`npm outdated -g --json` → object keyed by package name, each {current, latest}.</summary>
    public static IReadOnlyList<OutdatedPackage> ParseNpmJson(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (!JsonElementHelpers.TryParseJson(stdout, out var document) || document is null)
            return results;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return results;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object)
                    continue;

                var current = GetString(property.Value, "current");
                var latest = GetString(property.Value, "latest");

                if (latest.Length == 0 || string.Equals(current, latest, StringComparison.Ordinal))
                    continue;

                // npm also lists a package installed AHEAD of its `latest` tag (an @next/@beta install),
                // because installed != wanted; offering `latest` there would be a downgrade.
                if (current.Length > 0 && !IsNewer(current, latest))
                    continue;

                results.Add(new OutdatedPackage(property.Name, property.Name, NullIfEmpty(current), latest));
            }
        }

        return results;
    }

    /// <summary>
    /// The re-check for npm: `npm list -g &lt;id&gt; --depth=0 --json` -> {"dependencies":{"&lt;id&gt;":
    /// {"version":"x.y.z"}}}. A package that is not installed simply has no entry, not a
    /// parse failure.
    /// </summary>
    public static string? ParseNpmListVersion(string stdout, string id)
    {
        if (!JsonElementHelpers.TryParseJson(stdout, out var document) || document is null)
            return null;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("dependencies", out var dependencies)
                || dependencies.ValueKind != JsonValueKind.Object)
                return null;

            foreach (var property in dependencies.EnumerateObject())
            {
                if (!string.Equals(property.Name, id, StringComparison.Ordinal))
                    continue;

                var version = GetString(property.Value, "version");
                return NullIfEmpty(version);
            }
        }

        return null;
    }

}
