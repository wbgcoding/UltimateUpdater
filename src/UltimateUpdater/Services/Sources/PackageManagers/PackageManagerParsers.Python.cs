using System.Text.Json;

namespace UltimateUpdater.Services.Sources.PackageManagers;

public static partial class PackageManagerParsers
{
    /// <summary>`pip list --outdated --format=json` → array of {name, version, latest_version}.</summary>
    public static IReadOnlyList<OutdatedPackage> ParsePipJson(string stdout)
    {
        var results = new List<OutdatedPackage>();
        if (!JsonElementHelpers.TryParseJson(stdout, out var document) || document is null)
            return results;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return results;

            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    continue;

                var name = GetString(element, "name");
                var version = GetString(element, "version");
                var latest = GetString(element, "latest_version");

                if (name.Length == 0 || latest.Length == 0)
                    continue;

                results.Add(new OutdatedPackage(name, name, NullIfEmpty(version), latest));
            }
        }

        return results;
    }

    /// <summary>
    /// The re-check for pip: `pip show &lt;id&gt;` -> a plain "Label: value" listing, one label per
    /// line; "Version:" is the one this needs. Not JSON (pip's `show` command has no `--format` option),
    /// so this reads the label the same way winget's own label:value output already is
    /// (<see cref="WingetUpgradeParser.ParseShowReleaseDate"/>).
    /// </summary>
    public static string? ParsePipShowVersion(string stdout)
    {
        const string label = "Version:";

        foreach (var rawLine in SplitLines(stdout))
        {
            var line = rawLine.Trim();
            if (line.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                return NullIfEmpty(line[label.Length..].Trim());
        }

        return null;
    }

    /// <summary>
    /// `pipx list --json` → {"venvs": {name: {"metadata": {"main_package": {"package", "package_version"}}}}}.
    /// pipx has no "outdated" mode, so this is every installed package, not a confirmed pending update;
    /// PipxSource then checks each one against PyPI and keeps only those genuinely behind.
    /// </summary>
    public static IReadOnlyList<OutdatedPackage> ParsePipxJson(string json)
    {
        var results = new List<OutdatedPackage>();
        if (!JsonElementHelpers.TryParseJson(json, out var document) || document is null)
            return results;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("venvs", out var venvs) ||
                venvs.ValueKind != JsonValueKind.Object)
            {
                return results;
            }

            foreach (var venv in venvs.EnumerateObject())
            {
                if (venv.Value.ValueKind != JsonValueKind.Object ||
                    !venv.Value.TryGetProperty("metadata", out var metadata) ||
                    metadata.ValueKind != JsonValueKind.Object ||
                    !metadata.TryGetProperty("main_package", out var mainPackage) ||
                    mainPackage.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var package = GetString(mainPackage, "package");
                var version = GetString(mainPackage, "package_version");
                if (package.Length == 0)
                    continue;

                results.Add(new OutdatedPackage(package, package, NullIfEmpty(version), null));
            }
        }

        return results;
    }

    /// <summary>
    /// `uv tool list`; one line per tool, then one indented "- name" line per executable it provides:
    /// graphifyy v0.9.26
    /// - graphify
    /// - graphify-mcp
    /// ruff v0.15.20
    /// - ruff
    /// Only the tool lines are wanted. The executable lines are skipped by their leading dash, which is also
    /// what a message line would never start with. No available version: uv only knows what is installed, so
    /// the source asks PyPI per tool (verified against the real output).
    /// </summary>
    public static IReadOnlyList<OutdatedPackage> ParseUvToolList(string output)
    {
        var results = new List<OutdatedPackage>();

        foreach (var raw in SplitLines(output))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '-')
                continue;

            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || fields[1].Length < 2 || fields[1][0] != 'v' || !char.IsDigit(fields[1][1]))
                continue;

            results.Add(new OutdatedPackage(fields[0], fields[0], fields[1][1..], null));
        }

        return results;
    }

    private static readonly System.Text.RegularExpressions.Regex UvRequiredSpecifier = new(
        @"\[required:\s*(?<spec>[^\]]{1,200})\]", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// `uv tool list --show-version-specifiers` → the version bound each tool was installed with, keyed by
    /// the normalized tool name: "cowsay v5.0 [required: &lt;6]" gives cowsay → "&lt;6". A tool installed
    /// without a bound has no "[required: ...]" part and is simply absent from the result.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseUvToolSpecifiers(string output)
    {
        var results = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var raw in SplitLines(output))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '-')
                continue;

            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || fields[1].Length < 2 || fields[1][0] != 'v' || !char.IsDigit(fields[1][1]))
                continue;

            var match = UvRequiredSpecifier.Match(line);
            if (match.Success)
                results[Pep440.NormalizeName(fields[0])] = match.Groups["spec"].Value.Trim();
        }

        return results;
    }

}
