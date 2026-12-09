namespace UltimateUpdater.Services.Sources.PackageManagers;

public static partial class PackageManagerParsers
{
    /// <summary>
    /// `sdkmanager --list` has two layouts. The CLASSIC one prints an "Available Updates:" table further
    /// down the same output as the installed-packages table, columns pipe-separated. The NEWER one (no
    /// updates table at all) prints an "Installed packages:" section and an "Available packages:" section,
    /// columns separated by runs of whitespace; an available version can carry a trailing "(+n)" meaning
    /// further versions exist beyond the one shown. Overload without <paramref name="recognized"/> is for
    /// callers (tests, mostly) that do not need to tell "genuinely nothing to report" apart from
    /// "could not read this at all".
    /// </summary>
    public static IReadOnlyList<OutdatedPackage> ParseSdkManagerList(string stdout) =>
        ParseSdkManagerList(stdout, out _);

    /// <param name="recognized">
    /// True once either layout's own header was seen, even when that layout then yields zero rows: an
    /// empty result from a RECOGNIZED layout is a genuine "no updates" answer, not a parse failure.
    /// </param>
    public static IReadOnlyList<OutdatedPackage> ParseSdkManagerList(string stdout, out bool recognized)
    {
        recognized = false;
        var results = new List<OutdatedPackage>();
        if (string.IsNullOrWhiteSpace(stdout))
            return results;

        var lines = SplitLines(stdout).ToList();

        // The classic layout prints "Installed packages:", "Available Packages:" and "Available
        // Updates:" sections, so the packages header alone cannot tell the two apart; the newer layout
        // has no updates table at all, so an "Available Updates" line means classic.
        if (lines.Any(l => string.Equals(l.Trim(), "Available packages:", StringComparison.OrdinalIgnoreCase))
            && !lines.Any(l => l.Contains("Available Updates", StringComparison.OrdinalIgnoreCase)))
        {
            recognized = true;
            return ParseSdkManagerNewLayout(lines);
        }

        // The newest command-line tools list everything in one "Installed packages:" section and mark a
        // package that has an update inline ("37.1.11  ->  37.2.12"); there is no updates table.
        if (!lines.Any(l => l.Contains("Available Updates", StringComparison.OrdinalIgnoreCase))
            && TryParseSdkManagerInlineLayout(lines, out var inlineRows))
        {
            recognized = true;
            return inlineRows;
        }

        var pastHeader = false;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            if (!pastHeader)
            {
                if (line.Contains("Available Updates", StringComparison.OrdinalIgnoreCase))
                {
                    pastHeader = true;
                    recognized = true;
                }
                continue;
            }

            var parts = line.Split('|').Select(p => p.Trim()).ToArray();
            if (parts.Length != 3 || parts.Any(p => p.Length == 0))
                continue;

            // the column header row and the "-------|-----|-----" divider both split into 3 non-empty
            // parts too, so they need their own rejection rather than falling out of the length check
            if (string.Equals(parts[0], "ID", StringComparison.OrdinalIgnoreCase) || parts[0].All(c => c == '-'))
                continue;

            results.Add(new OutdatedPackage(parts[0], parts[0], parts[1], parts[2]));
        }

        return results;
    }

    /// <summary>
    /// Reads the "Installed packages:" and "Available packages:" sections and emits one row per path
    /// present in both where the available version is strictly newer (a "(+n)" suffix on the available
    /// column means further versions exist and is stripped before comparing, never treated as part of the
    /// version itself). A path that only exists in "available" is NOT an update, it was never installed.
    /// </summary>
    private static IReadOnlyList<OutdatedPackage> ParseSdkManagerNewLayout(IEnumerable<string> lines)
    {
        var installed = new Dictionary<string, string>(StringComparer.Ordinal);
        var available = new Dictionary<string, string>(StringComparer.Ordinal);
        var section = 0; // 0 = none yet, 1 = Installed packages, 2 = Available packages

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (string.Equals(trimmed, "Installed packages:", StringComparison.OrdinalIgnoreCase))
            {
                section = 1;
                continue;
            }

            if (string.Equals(trimmed, "Available packages:", StringComparison.OrdinalIgnoreCase))
            {
                section = 2;
                continue;
            }

            if (section == 0 || trimmed.Length == 0)
                continue;

            var parts = SdkManagerColumns.Split(trimmed);
            if (parts.Length < 2)
                continue;

            var path = parts[0].Trim();
            var version = StripUpdateCountSuffix(parts[1].Trim());

            // Also rejects the section's own column header ("Path  Version  Description") and any
            // "-------  -------" divider row, neither of which starts with a digit.
            if (path.Length == 0 || !LooksLikeVersion(version))
                continue;

            var target = section == 1 ? installed : available;
            target.TryAdd(path, version);
        }

        var results = new List<OutdatedPackage>();
        foreach (var (path, installedVersion) in installed)
        {
            if (available.TryGetValue(path, out var availableVersion) && IsNewer(installedVersion, availableVersion))
                results.Add(new OutdatedPackage(path, path, installedVersion, availableVersion));
        }

        return results;
    }

    private static readonly System.Text.RegularExpressions.Regex SdkManagerInlineRow = new(
        @"^(?<path>\S+)\s{2,}(?<installed>\d\S*)(?:\s+->\s+(?<available>\d\S*))?(?:\s|$)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// The inline layout: a whitespace-column "Installed packages:" section, no pipes. Recognised as soon as
    /// the section holds one package row, with or without an update marker, because the tool prints the
    /// same listing when everything is current (and then exits non-zero). An offered version that is not
    /// newer (a downgrade) is dropped like in the other layouts.
    /// </summary>
    private static bool TryParseSdkManagerInlineLayout(IEnumerable<string> lines, out IReadOnlyList<OutdatedPackage> rows)
    {
        var results = new List<OutdatedPackage>();
        var inSection = false;
        var sawRow = false;

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (string.Equals(trimmed, "Installed packages:", StringComparison.OrdinalIgnoreCase))
            {
                inSection = true;
                continue;
            }

            if (!inSection || trimmed.Length == 0 || trimmed.Contains('|'))
                continue;

            var match = SdkManagerInlineRow.Match(trimmed);
            if (!match.Success)
                continue;

            sawRow = true;
            var installed = match.Groups["installed"].Value;
            if (match.Groups["available"] is { Success: true } available && IsNewer(installed, available.Value))
                results.Add(new OutdatedPackage(match.Groups["path"].Value, match.Groups["path"].Value, installed, available.Value));
        }

        rows = results;
        return sawRow;
    }

    /// <summary>Splits a trimmed sdkmanager table row on runs of two or more spaces, its column
    /// separator in the new whitespace-column layout (a single space inside "3.0.0 (+1)" must survive).</summary>
    private static readonly System.Text.RegularExpressions.Regex SdkManagerColumns = new(
        @"\s{2,}", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Strips a trailing "(+n)" marker the new layout adds to an available version when further
    /// versions exist beyond the one shown; it is a count, never part of the version itself.</summary>
    private static string StripUpdateCountSuffix(string version)
    {
        var index = version.IndexOf(" (+", StringComparison.Ordinal);
        return index < 0 ? version : version[..index].TrimEnd();
    }

}
