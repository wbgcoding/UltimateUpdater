using System.Text.Json;

namespace UltimateUpdater.Services.Sources.PackageManagers;

/// <param name="BeyondConstraint">True when the tool says the available version lies outside the
/// installed package's own version constraint (Composer's "update-possible"), so a plain update of
/// the package cannot reach it.</param>
public sealed record OutdatedPackage(string Id, string Name, string? Installed, string? Available, bool BeyondConstraint = false);

/// <summary>
/// Pure text→data parsers for the CLI package managers. No process launching here, so every one of
/// these is directly unit-testable. All of them must tolerate garbage: skip the bad row, never throw.
/// </summary>
public static partial class PackageManagerParsers
{
    /// <summary>
    /// The first version-shaped token in a tool's own version output. `--version` has no agreed format;
    /// "1.3.14", "deno 2.9.4 (stable, …)", "uv 0.9.7 (abc1234 2026-01-01)" are all real; but they all put a
    /// dotted number somewhere in the first line or two, and the first one is always the tool's own.
    /// Returns null rather than guessing when there is no such token.
    /// </summary>
    public static string? FirstVersionToken(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var match = VersionToken.Match(output);
        return match.Success ? match.Value : null;
    }

    /// <summary>
    /// Two or three dotted numbers, optionally with a pre-release or build suffix. Bounded on purpose
    /// (ReDoS-safe: no nesting, every part has a fixed upper length); this runs on tool output.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex VersionToken = new(
        @"\d{1,9}\.\d{1,9}(?:\.\d{1,9}){0,2}(?:[-+][0-9A-Za-z.]{1,32})?",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// True when a newer version is available. Build metadata (after a "+") takes no part. Equal numeric
    /// cores are ordered by SemVer pre-release precedence when both suffixes are SemVer shaped, and are
    /// NOT offered when they are not (no confident order, so no row). Only an unparseable numeric core
    /// falls back to string inequality.
    /// This is the generic comparator for tool output, which is lenient on purpose: a "v" prefix, two parts
    /// and padding are accepted, and an odd format still shows a row. The pre-release order comes from
    /// <see cref="SelfUpdate.UpdateManifest.ComparePrerelease"/>, so the two agree wherever both accept the
    /// input. They differ in one place on purpose: <see cref="SelfUpdate.UpdateManifest.IsNewer"/> gates the
    /// install of a downloaded program and answers "no" for anything that is not strict SemVer, while this
    /// one would rather offer a row than hide an update. Python packages (<c>Pep440</c>) and the NVIDIA driver
    /// number are their own schemes and call this only for what they cannot read.
    /// </summary>
    public static bool IsNewer(string? installed, string? available)
    {
        if (string.IsNullOrWhiteSpace(available))
            return false;
        if (string.IsNullOrWhiteSpace(installed))
            return true;

        var (installedCore, installedSuffix) = SplitSuffix(WithoutVPrefix(installed));
        var (availableCore, availableSuffix) = SplitSuffix(WithoutVPrefix(available));

        if (Version.TryParse(WithMinor(installedCore), out var installedVersion) &&
            Version.TryParse(WithMinor(availableCore), out var availableVersion))
        {
            installedVersion = Padded(installedVersion);
            availableVersion = Padded(availableVersion);

            if (availableVersion != installedVersion)
                return availableVersion > installedVersion;

            // Same numeric core: comparing the numeric core ONLY would read
            // "1.0.0-beta" and "1.0.0" as equal, so the stable release would never be offered once a
            // pre-release build was installed. A release carrying no suffix outranks one that does;
            // semver's own rule. Two suffixes on the same core are ordered by semver precedence, but only
            // when both really are semver pre-releases: anything else has no order we can trust, and
            // offering a possible downgrade is worse than missing an update.
            if (installedSuffix.Length > 0 && availableSuffix.Length == 0)
                return true;
            if (installedSuffix.Length == 0)
                return false;

            return IsSemVerPrerelease(installedSuffix)
                && IsSemVerPrerelease(availableSuffix)
                && SelfUpdate.UpdateManifest.ComparePrerelease(installedSuffix, availableSuffix) < 0;
        }

        return !string.Equals(installed, available, StringComparison.OrdinalIgnoreCase);

        // Version.TryParse rejects a lone number, so "10" would otherwise fall to string inequality
        // and read "2" as an update over it.
        static string WithMinor(string core) => core.Length > 0 && core.All(char.IsAsciiDigit) ? core + ".0" : core;

        // Version treats a missing part as lower than zero, so "1.2" would read as older than "1.2.0" and
        // the same release would be offered as an update over itself.
        static Version Padded(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

        // Tags such as "v2.0.0" are numeric versions with a decoration; left in, Version.TryParse rejects
        // them and a downgrade would read as an update through the inequality fallback below.
        static string WithoutVPrefix(string value)
        {
            var trimmed = value.Trim();
            return trimmed.Length > 1 && (trimmed[0] is 'v' or 'V') && char.IsAsciiDigit(trimmed[1])
                ? trimmed[1..]
                : value;
        }

        // Version.Parse rejects pre-release suffixes, so the numeric core is compared separately from it.
        // Build metadata is dropped first so "1.0.0+abc" is the plain release it names.
        static (string Core, string Suffix) SplitSuffix(string value)
        {
            var plus = value.IndexOf('+');
            if (plus >= 0)
                value = value[..plus];

            var cut = value.IndexOf('-');
            return cut < 0 ? (value, string.Empty) : (value[..cut], value[(cut + 1)..]);
        }

        // Dot separated identifiers, each non-empty and made of [0-9A-Za-z-] only.
        static bool IsSemVerPrerelease(string suffix) =>
            suffix.Split('.').All(identifier => identifier.Length > 0
                && identifier.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
    }

    private static IEnumerable<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Split('\n');

    private static bool LooksLikeVersion(string value) => value.Length > 0 && char.IsDigit(value[0]);

    private static string GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
            return string.Empty;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number => value.ToString(),
            _ => string.Empty,
        };
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
