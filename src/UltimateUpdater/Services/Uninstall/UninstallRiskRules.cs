using System.Text.RegularExpressions;
using UltimateUpdater.Services.Cleanup;
using Subject = UltimateUpdater.Services.Uninstall.UninstallRiskClassifier.Subject;

namespace UltimateUpdater.Services.Uninstall;

/// <summary>
/// The ordered rule tables of <see cref="UninstallRiskClassifier"/> (docs/DESIGN.md, "Uninstaller risk rating"). A table
/// is a block of lines, one entry each:
/// <list type="bullet">
/// <item>plain text: a name pattern, matched on whole words ("amd" never matches "amd64"); "|" separates alternatives;</item>
/// <item>"v:" a vendor: its text as a name pattern AND as a publisher alias (publisher token prefix);</item>
/// <item>"p:" a publisher alias only (for vendor names too common as a word);</item>
/// <item>"s:" a Store package family prefix;</item>
/// <item>"re:" a regular expression with a leading word boundary, for names a plain pattern cannot say.</item>
/// </list>
/// Every name pattern is normalized like the name it is matched against. A pattern match that runs into the time limit
/// counts as a match: doubt raises the level.
/// </summary>
internal static partial class UninstallRiskRules
{
    /// <summary>The leading tokens of a publisher equal the vendor's tokens, never a text prefix.</summary>
    internal static bool HasTokenPrefix(string[] tokens, string[] vendorTokens)
    {
        if (vendorTokens.Length == 0 || tokens.Length < vendorTokens.Length)
            return false;

        for (var i = 0; i < vendorTokens.Length; i++)
        {
            if (!string.Equals(tokens[i], vendorTokens[i], StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    internal static string[] VendorTokens(string vendor) =>
        StripLegalForms(UninstallRiskClassifier.Tokens(UninstallRiskClassifier.NormalizeName(vendor)));

    /// <summary>Strips trailing legal forms repeatedly; one token always stays.</summary>
    internal static string[] StripLegalForms(string[] tokens)
    {
        var end = tokens.Length;
        while (end > 1)
        {
            var removed = false;
            foreach (var form in LegalForms)
            {
                if (form.Length < end && EndsWith(tokens, end, form))
                {
                    end -= form.Length;
                    removed = true;
                    break;
                }
            }

            if (!removed)
                break;
        }

        return end == tokens.Length ? tokens : tokens[..end];
    }

    private static bool EndsWith(string[] tokens, int end, string[] form)
    {
        for (var i = 0; i < form.Length; i++)
        {
            if (!string.Equals(tokens[end - form.Length + i], form[i], StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private enum Applies
    {
        Any,
        StoreOnly,
        NotStore,
    }

    /// <summary>One table: whole-word name patterns, regular expressions, publisher aliases and Store family prefixes.</summary>
    private sealed class Group
    {
        private readonly Regex? names;
        private readonly Regex[] patterns;
        private readonly string[][] publishers;
        private readonly string[] families;
        private readonly Applies applies;

        public Group(string entries, Applies applies = Applies.Any)
        {
            this.applies = applies;
            var nameParts = new List<string>();
            var regexes = new List<Regex>();
            var aliases = new List<string[]>();
            var prefixes = new List<string>();

            foreach (var raw in entries.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                    continue;

                if (line.StartsWith("re:", StringComparison.Ordinal))
                {
                    regexes.Add(new Regex(@"(?<![\p{L}\p{N}])(?:" + line[3..] + ")", RegexOptions.CultureInvariant, UninstallRiskClassifier.MatchTimeout));
                    continue;
                }

                var asVendor = line.StartsWith("v:", StringComparison.Ordinal);
                var asPublisher = line.StartsWith("p:", StringComparison.Ordinal);
                var asFamily = line.StartsWith("s:", StringComparison.Ordinal);
                var body = asVendor || asPublisher || asFamily ? line[2..] : line;

                foreach (var alternative in body.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (asFamily)
                    {
                        prefixes.Add(UninstallRiskClassifier.Lower(alternative.TrimEnd('*')));
                        continue;
                    }

                    var normalized = UninstallRiskClassifier.NormalizeName(alternative);
                    if (normalized.Length == 0)
                        throw new InvalidOperationException($"Empty rule entry: {line}");

                    if (!asPublisher)
                        nameParts.Add(Regex.Escape(normalized));

                    if (asVendor || asPublisher)
                    {
                        var tokens = VendorTokens(alternative);
                        if (tokens.Length == 0)
                            throw new InvalidOperationException($"Rule entry without a word: {line}");

                        aliases.Add(tokens);
                    }
                }
            }

            names = nameParts.Count == 0
                ? null
                : new Regex(@"(?<![\p{L}\p{N}])(?:" + string.Join('|', nameParts) + @")(?![\p{L}\p{N}])", RegexOptions.CultureInvariant, UninstallRiskClassifier.MatchTimeout);
            patterns = [.. regexes];
            publishers = [.. aliases];
            families = [.. prefixes];
        }

        public bool Matches(Subject subject)
        {
            var isStore = subject.Kind == UninstallEntryKind.StoreApp;
            if ((applies == Applies.StoreOnly && !isStore) || (applies == Applies.NotStore && isStore))
                return false;

            if (isStore && families.Length > 0)
            {
                var family = UninstallRiskClassifier.Lower(subject.Family);
                if (families.Any(prefix => family.StartsWith(prefix, StringComparison.Ordinal) || subject.Name.StartsWith(prefix, StringComparison.Ordinal)))
                    return true;
            }

            if (subject.Name.Length > 0 && NameMatches(subject.Name))
                return true;

            return subject.PublisherTokens.Length > 0 && publishers.Any(alias => HasTokenPrefix(subject.PublisherTokens, alias));
        }

        private bool NameMatches(string name)
        {
            try
            {
                return (names?.IsMatch(name) ?? false) || patterns.Any(pattern => pattern.IsMatch(name));
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
            }
        }
    }

    /// <summary>Rule 4: a package the table names, by source and id; null when the table does not know it.</summary>
    internal static UninstallRisk? RatePackage(string? sourceId, string? packageId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(packageId))
            return null;

        var source = UninstallRiskClassifier.Lower(sourceId.Trim());
        var id = UninstallRiskClassifier.Lower(packageId.Trim());
        var slash = id.LastIndexOf('/');
        if (source == "scoop" && slash >= 0)
            id = id[(slash + 1)..];

        return source switch
        {
            "chocolatey" => RateChocolatey(id),
            "scoop" => RateScoop(id),
            "pip" => Among(id, "pip", "setuptools") ? Itself() : null,
            "npm" or "pnpm" => Among(id, "npm", "corepack", "pnpm", "yarn") ? Itself() : null,
            "psgallery" => Among(id, "powershellget", "packagemanagement", "microsoft.powershell.psresourceget", "microsoft.winget.client") ? Itself() : null,
            "gcloud" => Among(id, "core", "gcloud", "bq", "gsutil") ? Itself() : null,
            "gem" => Among(id, "bundler", "rubygems-update") ? Itself() : null,
            "mise" => Among(id.Split('@')[0], "node", "python", "java", "go") ? Dev() : null,
            "volta" => Among(id.StartsWith("volta-", StringComparison.Ordinal) ? id["volta-".Length..] : id, "node", "npm", "yarn") ? Dev() : null,
            "pyenv-win" => Dev(),
            "android-sdk" => id is "platform-tools" or "emulator" || id.StartsWith("build-tools", StringComparison.Ordinal) || id.StartsWith("system-images", StringComparison.Ordinal) ? Dev() : null,
            _ => null,
        };
    }

    private static UninstallRisk? RateChocolatey(string id)
    {
        if (id.StartsWith("vcredist", StringComparison.Ordinal) || id.StartsWith("dotnet", StringComparison.Ordinal)
            || id.StartsWith("netfx-", StringComparison.Ordinal) || id is "directx" or "webview2-runtime")
            return Rated(CleanupRiskLevel.Risky, UninstallRiskReason.Runtime);

        if (IsKbNumber(id))
            return Rated(CleanupRiskLevel.Risky, UninstallRiskReason.Update);

        if (id == "chocolatey")
            return Itself();

        return IsDevRuntimePackage(id) || id == "git" ? Dev() : null;
    }

    private static UninstallRisk? RateScoop(string id)
    {
        if (id is "7zip" or "git")
            return Itself();

        return IsDevRuntimePackage(id) ? Dev() : null;
    }

    private static bool IsDevRuntimePackage(string id) =>
        DevRuntimePrefixes.Any(prefix => id.StartsWith(prefix, StringComparison.Ordinal)) || DevRuntimeNames.Contains(id, StringComparer.Ordinal);

    private static bool IsKbNumber(string id) =>
        id.Length > 2 && id.StartsWith("kb", StringComparison.Ordinal) && id.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;

}
