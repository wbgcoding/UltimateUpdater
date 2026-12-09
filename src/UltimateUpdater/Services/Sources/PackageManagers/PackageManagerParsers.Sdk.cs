using System.Text.Json;

namespace UltimateUpdater.Services.Sources.PackageManagers;

public static partial class PackageManagerParsers
{
    /// <summary>`gem outdated` → "name (installed &lt; available)" per line.</summary>
    public static IReadOnlyList<OutdatedPackage> ParseGemOutdated(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        foreach (var rawLine in SplitLines(stdout))
        {
            var line = rawLine.Trim();

            var open = line.IndexOf('(');
            var less = line.IndexOf('<', open + 1);
            var close = line.IndexOf(')', less + 1);
            if (open <= 0 || less < 0 || close < 0)
                continue;

            var name = line[..open].Trim();
            var installed = line[(open + 1)..less].Trim();
            var available = line[(less + 1)..close].Trim();

            if (name.Length == 0 || available.Length == 0)
                continue;

            results.Add(new OutdatedPackage(name, name, NullIfEmpty(installed), available));
        }

        return results;
    }

    /// <summary>`composer global outdated --format=json` → {"installed":[{name,version,latest}]}.</summary>
    public static IReadOnlyList<OutdatedPackage> ParseComposerJson(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (!JsonElementHelpers.TryParseJson(stdout, out var document) || document is null)
            return results;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("installed", out var installed) ||
                installed.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (var element in installed.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    continue;

                var name = GetString(element, "name");
                var version = GetString(element, "version");
                var latest = GetString(element, "latest");

                if (name.Length == 0 || latest.Length == 0 || string.Equals(version, latest, StringComparison.OrdinalIgnoreCase))
                    continue;

                // "semver-safe-update" is reachable with `composer update`; "update-possible" is a new
                // major the caret constraint does not reach, so the constraint has to change first. Only
                // a direct dependency gets that treatment: requiring a transitive one would make it a
                // root requirement of the global project as a side effect.
                var beyondConstraint =
                    string.Equals(GetString(element, "latest-status"), "update-possible", StringComparison.Ordinal)
                    && !(element.TryGetProperty("direct-dependency", out var direct) && direct.ValueKind == JsonValueKind.False);
                results.Add(new OutdatedPackage(name, name, NullIfEmpty(version), latest, beyondConstraint));
            }
        }

        return results;
    }

    /// <summary>`rustup check` → "&lt;name&gt; - Update available : X -&gt; Y" for each updatable component.</summary>
    public static IReadOnlyList<OutdatedPackage> ParseRustupCheck(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        foreach (var rawLine in SplitLines(stdout))
        {
            var line = rawLine.Trim();

            var marker = line.IndexOf("Update available", StringComparison.OrdinalIgnoreCase);
            if (marker < 0)
                continue;

            var arrow = line.IndexOf("->", marker, StringComparison.Ordinal);
            if (arrow < 0)
                continue;

            var dash = line.LastIndexOf(" - ", marker, StringComparison.Ordinal);
            var name = (dash > 0 ? line[..dash] : line[..marker]).Trim();
            if (name.Length == 0)
                continue;

            var colon = line.IndexOf(':', marker);
            var installed = colon > 0 && colon < arrow ? line[(colon + 1)..arrow].Trim() : string.Empty;
            var available = line[(arrow + 2)..].Trim();
            if (available.Length == 0)
                continue;

            // Real output carries a commit hash + date in parens after each version
            // ("1.97.1 (8bab26f4f 2026-07-14)"). The 62px version column has room
            // for neither, so drop everything from " (" on.
            results.Add(new OutdatedPackage(name, name, NullIfEmpty(TrimVersionSuffix(installed)), TrimVersionSuffix(available)));
        }

        return results;
    }

    private static string TrimVersionSuffix(string value)
    {
        var parenIndex = value.IndexOf(" (", StringComparison.Ordinal);
        if (parenIndex <= 0)
            return value;

        var trimmed = value[..parenIndex].Trim();
        return trimmed.Length > 0 ? trimmed : value;
    }

    /// <summary>
    /// `vcpkg update` (classic mode). Shape taken from Microsoft's own vcpkg command reference
    /// (learn.microsoft.com/en-us/vcpkg/commands/update); not run against a live vcpkg install:
    /// The following packages differ from their port versions:
    /// corrade:x64-windows 2020.06#4 -> 2020.06#5
    /// magnum:x64-windows 2020.06#11 -> 2020.06#12
    /// To update these packages and all dependencies, run
    /// .\vcpkg upgrade
    /// The id carries the triplet: the same port can be installed for more than one triplet
    /// (x64-windows and x86-windows side by side) and each is its own independent upgrade.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex VcpkgUpdateLine = new(
        @"^\s*(?<port>[^:\s]+):(?<triplet>\S+)\s+(?<old>\S+)\s*->\s*(?<new>\S+)\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static IReadOnlyList<OutdatedPackage> ParseVcpkgUpdate(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        foreach (var rawLine in SplitLines(stdout))
        {
            var match = VcpkgUpdateLine.Match(rawLine);
            if (!match.Success)
                continue;

            var port = match.Groups["port"].Value;
            var triplet = match.Groups["triplet"].Value;
            var id = $"{port}:{triplet}";

            results.Add(new OutdatedPackage(id, port, match.Groups["old"].Value, match.Groups["new"].Value));
        }

        return results;
    }

    /// <summary>
    /// `gh extension list` is tab-separated; a leading "*" column is gh's own "update available" marker,
    /// and only those rows are returned; the rest are already current and have nothing to offer.
    /// </summary>
    public static IReadOnlyList<OutdatedPackage> ParseGhExtensionList(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        foreach (var rawLine in SplitLines(stdout))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
                continue;

            var fields = rawLine.Split('\t').Select(f => f.Trim()).ToArray();
            if (fields.Length == 0 || fields[0] != "*")
                continue;

            var rest = fields[1..];
            if (rest.Length < 2)
                continue;

            var repo = rest.FirstOrDefault(f => f.Contains('/'));
            var version = rest.LastOrDefault(f => f.Length > 0 && !f.Contains('/') && (f[0] == 'v' || char.IsDigit(f[0])));
            if (repo is null || version is null)
                continue;

            results.Add(new OutdatedPackage(repo, repo, version, null));
        }

        return results;
    }

    /// <summary>
    /// `code --list-extensions --show-versions` → "publisher.name@1.2.3" per line. `code` reports every
    /// installed extension, not just outdated ones, so the result is only the installed list; the
    /// Marketplace check in VsCodeExtensionSource decides what is behind, and its install always asks for the latest.
    /// </summary>
    public static IReadOnlyList<OutdatedPackage> ParseVsCodeExtensions(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        foreach (var rawLine in SplitLines(stdout))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            var at = line.LastIndexOf('@');
            if (at <= 0 || at == line.Length - 1)
                continue;

            var id = line[..at];
            var version = line[(at + 1)..];
            if (id.Length == 0 || version.Length == 0)
                continue;

            results.Add(new OutdatedPackage(id, id, version, null));
        }

        return results;
    }

    /// <summary>
    /// One outdated gcloud component, with the download size gcloud itself reports.
    /// </summary>
    public readonly record struct GcloudComponent(string Id, string Name, string Installed, string Available, long? Size);

    /// <summary>
    /// `gcloud components list --format=json`; an array of every component, installed or not. Verified
    /// against the real output on a clean VM:
    /// { "id": "bq", "name": "BQ Command Line Tool", "current_version_string": "2.1.35",
    /// "latest_version_string": "2.1.35", "size": 1973488, "state": { "name": "Installed" } }
    /// A null <c>current_version_string</c> means "not installed"; those are offers to ADD a component, not
    /// updates, and are skipped. The decision compares the two versions rather than reading
    /// <c>state.name</c>: that is gcloud's own wording, and only "Installed" and "Not Installed" have been
    /// seen, so relying on a third value would be a guess. The "your version is…"
    /// chatter gcloud prints goes to stderr, and any leading noise on stdout is skipped by starting at the array.
    /// </summary>
    public static IReadOnlyList<GcloudComponent> ParseGcloudComponents(string output)
    {
        var results = new List<GcloudComponent>();

        if (string.IsNullOrWhiteSpace(output))
            return results;

        var start = output.IndexOf('[');
        if (start < 0 || !JsonElementHelpers.TryParseJson(output[start..], out var document) || document is null)
            return results;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return results;

            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    continue;

                var id = GetString(element, "id");
                var installed = GetString(element, "current_version_string");
                var latest = GetString(element, "latest_version_string");

                if (id.Length == 0 || installed.Length == 0 || latest.Length == 0)
                    continue;

                if (!IsNewer(installed, latest))
                    continue;

                var name = GetString(element, "name");
                long? size = element.TryGetProperty("size", out var sizeValue)
                             && sizeValue.ValueKind == JsonValueKind.Number
                             && sizeValue.TryGetInt64(out var bytes) && bytes > 0
                    ? bytes
                    : null;

                results.Add(new GcloudComponent(id, name.Length > 0 ? name : id, installed, latest, size));
            }
        }

        return results;
    }

}
