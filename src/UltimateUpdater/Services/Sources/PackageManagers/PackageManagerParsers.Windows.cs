using System.Text.Json;

namespace UltimateUpdater.Services.Sources.PackageManagers;

public static partial class PackageManagerParsers
{
    /// <summary>`choco outdated -r` → `name|current|available|pinned` per line. Pinned packages are excluded.</summary>
    public static IReadOnlyList<OutdatedPackage> ParseChocolatey(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        foreach (var rawLine in SplitLines(stdout))
        {
            var parts = rawLine.Split('|');
            if (parts.Length < 3)
                continue;

            var name = parts[0].Trim();
            var current = parts[1].Trim();
            var available = parts[2].Trim();
            var pinned = parts.Length > 3 && bool.TryParse(parts[3].Trim(), out var isPinned) && isPinned;

            // choco prints a package it cannot find on any source as "name|ver|ver|false" (installed version
            // as the "available" one): not an update, and offered it never went away.
            if (name.Length == 0 || available.Length == 0 || pinned
                || string.Equals(current, available, StringComparison.OrdinalIgnoreCase))
                continue;

            results.Add(new OutdatedPackage(name, name, current, available));
        }

        return results;
    }

    /// <summary>Start offsets of each run of dashes in a table's rule line.</summary>
    private static int[] DashRunStarts(string rule)
    {
        var starts = new List<int>();
        for (var i = 0; i < rule.Length; i++)
        {
            if (rule[i] == '-' && (i == 0 || rule[i - 1] != '-'))
                starts.Add(i);
        }

        return starts.ToArray();
    }

    private static string SliceColumn(string line, int[] starts, int index)
    {
        var start = starts[index];
        if (start >= line.Length)
            return string.Empty;

        var end = index + 1 < starts.Length ? Math.Min(starts[index + 1], line.Length) : line.Length;
        return line[start..end].Trim();
    }

    /// <summary>
    /// `scoop status` table. Column layout varies between scoop versions, so rows are split on runs
    /// of whitespace and only rows whose 2nd and 3rd fields look like versions are accepted.
    /// </summary>
    public static IReadOnlyList<OutdatedPackage> ParseScoopStatus(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        // scoop status also lists apps that are NOT outdated (missing dependencies, failed, deprecated): their
        // "Latest Version" cell is empty and an Info column follows ("foo  1.0    7zip"). Split on whitespace,
        // the Info text was read as the available version. With the dashed rule known, columns are read by
        // position instead.
        int[]? columnStarts = null;

        foreach (var rawLine in SplitLines(stdout))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (line.StartsWith("---", StringComparison.Ordinal))
            {
                columnStarts = DashRunStarts(rawLine.TrimEnd());
                continue;
            }

            // A held app is listed as outdated, but `scoop update` skips it with a warning and exits 0: the row
            // would come back after every "successful" update.
            if (line.Contains("Held package", StringComparison.OrdinalIgnoreCase))
                continue;

            string name, installed, available;
            if (columnStarts is { Length: >= 3 })
            {
                name = SliceColumn(rawLine, columnStarts, 0);
                installed = SliceColumn(rawLine, columnStarts, 1);
                available = SliceColumn(rawLine, columnStarts, 2);
                if (name.Length == 0 || installed.Length == 0 || available.Length == 0)
                    continue;
            }
            else
            {
                var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 3)
                    continue;

                name = fields[0];
                installed = fields[1];
                available = fields[2];
            }

            // The header row's own column name, not a package; rejected EXPLICITLY.
            if (string.Equals(name, "Name", StringComparison.OrdinalIgnoreCase))
                continue;

            // demanding a LEADING digit rejected genuinely valid scoop versions that are not
            // numeric at all; "nightly", "current", a bare "v1.2". Widened to "contains a digit
            // somewhere, or is one of scoop's own non-numeric version words"; still narrow enough to
            // reject ordinary prose (a status line with no table to parse at all).
            if (!LooksLikeScoopVersion(installed) || !LooksLikeScoopVersion(available))
                continue;

            if (string.Equals(installed, available, StringComparison.OrdinalIgnoreCase))
                continue;

            results.Add(new OutdatedPackage(name, name, installed, available));
        }

        return results;
    }

    /// <summary>
    /// The re-check for Chocolatey: `choco list &lt;id&gt; --exact --limit-output` -> the same
    /// `name|version` shape as <see cref="ParseChocolatey"/>, just one row. Matched by id (choco lower-cases
    /// it in this output, --exact already narrowed the search) rather than trusted positionally, so a
    /// warning banner Chocolatey prints on its own line can never be misread as the package row.
    /// </summary>
    public static string? ParseChocolateyExactVersion(string stdout, string id)
    {
        foreach (var rawLine in SplitLines(stdout))
        {
            var parts = rawLine.Split('|');
            if (parts.Length < 2)
                continue;

            var name = parts[0].Trim();
            if (string.Equals(name, id, StringComparison.OrdinalIgnoreCase))
                return NullIfEmpty(parts[1].Trim());
        }

        return null;
    }

    /// <summary>
    /// `dotnet tool list --global` table: PackageId / Version / Commands, separated by a dashed rule.
    /// Only the installed set is returned here; latest versions come from NuGet separately.
    /// </summary>
    public static IReadOnlyList<OutdatedPackage> ParseDotnetToolList(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        var pastHeader = false;

        foreach (var rawLine in SplitLines(stdout))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (line.StartsWith("---", StringComparison.Ordinal))
            {
                pastHeader = true;
                continue;
            }

            if (!pastHeader)
                continue;

            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || !LooksLikeVersion(fields[1]))
                continue;

            results.Add(new OutdatedPackage(fields[0], fields[0], fields[1], null));
        }

        return results;
    }

    /// <summary>NuGet flat-container index → newest STABLE version, ignoring pre-releases.</summary>
    public static string? ParseNuGetLatestStable(string json) => ParseNuGetStableVersions(json).LastOrDefault();

    /// <summary>
    /// NuGet flat-container index → every STABLE version, oldest first (the feed's own order). The index
    /// also lists unlisted versions; whether one of them is listed is asked of the registration leaf.
    /// </summary>
    public static IReadOnlyList<string> ParseNuGetStableVersions(string json)
    {
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return [];

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("versions", out var versions) ||
                versions.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var stable = new List<string>();
            foreach (var element in versions.EnumerateArray())
            {
                // GetString() throws on anything that is not a JSON string, and this parser's caller
                // does not catch that; one odd entry in the feed would have made every .NET tool
                // update disappear behind a provider error instead of being skipped.
                if (element.ValueKind != JsonValueKind.String)
                    continue;

                var value = element.GetString();
                if (string.IsNullOrWhiteSpace(value) || value.Contains('-'))
                    continue;
                stable.Add(value);
            }

            // the feed is ordered oldest→newest, so the last stable entry is the newest one
            return stable;
        }
    }

    /// <summary>
    /// A NuGet-shaped OData v2 feed (the PowerShell Gallery's, and Chocolatey's) → the Version of the
    /// single entry it returned. Read namespace-agnostically, and only when the feed really did narrow to
    /// one package: more than one entry means the query matched something other than what was asked for,
    /// and picking one of them would attach a foreign package's version to this row.
    /// </summary>
    public static string? ParseODataLatestVersion(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;

        try
        {
            var root = System.Xml.Linq.XDocument.Parse(xml).Root;
            if (root is null)
                return null;

            var entries = root.Elements()
                .Where(e => e.Name.LocalName.Equals("entry", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (entries.Count != 1)
                return null;

            var version = entries[0].Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase))
                ?.Value.Trim();

            return string.IsNullOrEmpty(version) ? null : version;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>Our PowerShell helper emits [{Name, Installed}] for the user's own PSGallery modules.</summary>
    public static IReadOnlyList<OutdatedPackage> ParsePsGalleryInstalledJson(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (!JsonElementHelpers.TryParseJson(stdout, out var document) || document is null)
            return results;

        using (document)
        {
            // A single module comes back as a bare object, several as an array; ConvertTo-Json does not
            // wrap one element in a list.
            var elements = document.RootElement.ValueKind switch
            {
                JsonValueKind.Array => document.RootElement.EnumerateArray().ToList(),
                JsonValueKind.Object => [document.RootElement],
                _ => new List<JsonElement>(),
            };

            foreach (var element in elements)
            {
                if (element.ValueKind != JsonValueKind.Object)
                    continue;

                var name = GetString(element, "Name");
                var installed = GetString(element, "Installed");

                if (name.Length == 0 || installed.Length == 0)
                    continue;

                results.Add(new OutdatedPackage(name, name, installed, null));
            }
        }

        return results;
    }

    /// <summary>Scoop-specific, wider than <see cref="LooksLikeVersion"/>: a digit
    /// anywhere, not only leading, plus scoop's own recognised non-numeric version words.</summary>
    private static readonly HashSet<string> ScoopVersionKeywords =
        new(StringComparer.OrdinalIgnoreCase) { "nightly", "current", "latest", "unknown", "head", "master", "main" };

    private static bool LooksLikeScoopVersion(string value) =>
        value.Length > 0 && (value.Any(char.IsDigit) || ScoopVersionKeywords.Contains(value));

}
