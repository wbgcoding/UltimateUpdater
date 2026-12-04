using System.IO;
using System.Text.Json;

namespace UltimateUpdater.Services.Sources.PackageManagers;

/// <summary>
/// The npm half: on click only, `npm view &lt;package&gt; &lt;field&gt; --json` (once for "repository", once
/// for "homepage": with two fields npm prints a bare value, not an object, when only one of them exists, so
/// the field cannot be told from the output) names the package's repository and homepage; never called during a scan or the registry-based background
/// enrichment (<c>NpmEnrichment</c> deliberately never touches the changelog fields, see its own doc
/// comment, precisely so a changelog button pointing at the same URL its info-link already uses does not
/// duplicate that button). Two real captured shapes back the parser (`npm view react homepage repository
/// --json` and `npm view left-pad homepage repository --json`): a package's "repository"
/// field can be a plain JSON string or an object with a "url", and that url can be a plain
/// "git+https://..." (react) or an ssh form, "git+ssh://<user>@github.com/..." (left-pad) that
/// <see cref="GitHubReleaseParsers.TryExtractOwnerRepo"/> does not accept. The ssh/shorthand cases are
/// deliberately left unrecognised, this project's "never guess a URL" rule, and fall back to the
/// homepage instead of a hand-rolled second recogniser.
/// </summary>
public static class NpmChangelogLookup
{
    private static readonly TimeSpan LookupTimeout = ExternalCallTimeouts.Default;

    /// <summary><paramref name="Failed"/> is set when npm could not be asked (missing, timed out, offline, any
    /// error but "no such package"): the empty result then says nothing about the package and must not be remembered.</summary>
    public readonly record struct NpmChangelogSource(string? RepositoryUrl, string? Homepage, bool Failed = false);

    /// <summary>
    /// Runs `npm view &lt;package&gt; repository --json` and the same for `homepage`. Never throws: a
    /// missing/unpublished package, a timeout, or npm itself being unavailable all degrade to an empty
    /// result, the same discipline as every other on-click enrichment fetch in this project.
    /// </summary>
    public static async Task<NpmChangelogSource> LookupAsync(
        string packageName, LoggingService logging, CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsSafePositionalArgument(packageName))
            return default;

        var repository = ViewFieldAsync(packageName, "repository", logging, cancellationToken);
        var homepage = ViewFieldAsync(packageName, "homepage", logging, cancellationToken);
        await Task.WhenAll(repository, homepage);
        return new NpmChangelogSource(
            repository.Result.RepositoryUrl, homepage.Result.Homepage, repository.Result.Failed || homepage.Result.Failed);
    }

    private static async Task<NpmChangelogSource> ViewFieldAsync(
        string packageName, string field, LoggingService logging, CancellationToken cancellationToken)
    {
        ProcessResult result;
        try
        {
            result = await ProcessRunner.RunAsync(
                "npm", ["view", packageName, field, "--json"], LookupTimeout, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            logging.Warn($"npm: changelog lookup for '{packageName}' failed: {ex.Message}");
            return new NpmChangelogSource(null, null, Failed: true);
        }

        return FromResult(result, field);
    }

    /// <summary>
    /// One `npm view` run → what it found. An unpublished/removed package makes `npm view` exit non-zero
    /// with an E404 error object on stdout: that is a real "nothing found". Every other failed run (a
    /// timeout, offline, a broken npm) is flagged <see cref="NpmChangelogSource.Failed"/> so it is never
    /// folded into that same "found nothing" answer and remembered as one.
    /// </summary>
    internal static NpmChangelogSource FromResult(ProcessResult result, string field)
    {
        if (result.TimedOut)
            return new NpmChangelogSource(null, null, Failed: true);

        if (result.ExitCode != 0)
        {
            return result.StandardOutput.Contains("E404", StringComparison.Ordinal)
                ? default
                : new NpmChangelogSource(null, null, Failed: true);
        }

        return ParseView(result.StandardOutput, field);
    }

    /// <summary>
    /// Pure parse of the `--json` output above. Malformed or unexpected JSON returns an empty result, never
    /// throws. <paramref name="singleField"/> names the one field a single-field query asked for ("homepage"
    /// or "repository"): its output is the bare value (a string, or for a repository possibly the object),
    /// not wrapped in a key.
    /// </summary>
    public static NpmChangelogSource ParseView(string stdout, string? singleField = null)
    {
        if (string.IsNullOrWhiteSpace(stdout))
            return default;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(stdout);
        }
        catch (JsonException)
        {
            return default;
        }

        using (document)
        {
            var root = document.RootElement;
            if (singleField is not null && root.ValueKind == JsonValueKind.String)
            {
                var text = root.GetString();
                if (string.IsNullOrWhiteSpace(text))
                    return default;

                return singleField == "homepage" ? new NpmChangelogSource(null, text) : new NpmChangelogSource(text, null);
            }

            if (singleField == "repository" && root.ValueKind == JsonValueKind.Object
                && !root.TryGetProperty("repository", out _)
                && root.TryGetProperty("url", out var bareUrl) && bareUrl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(bareUrl.GetString()))
            {
                return new NpmChangelogSource(bareUrl.GetString(), null);
            }

            if (root.ValueKind != JsonValueKind.Object)
                return default;

            var homepage = root.TryGetProperty("homepage", out var homepageElement)
                && homepageElement.ValueKind == JsonValueKind.String
                ? homepageElement.GetString()
                : null;

            string? repositoryUrl = null;
            if (root.TryGetProperty("repository", out var repository))
            {
                if (repository.ValueKind == JsonValueKind.String)
                    repositoryUrl = repository.GetString();
                else if (repository.ValueKind == JsonValueKind.Object
                    && repository.TryGetProperty("url", out var urlElement)
                    && urlElement.ValueKind == JsonValueKind.String)
                    repositoryUrl = urlElement.GetString();
            }

            return new NpmChangelogSource(
                string.IsNullOrWhiteSpace(repositoryUrl) ? null : repositoryUrl,
                string.IsNullOrWhiteSpace(homepage) ? null : homepage);
        }
    }

    /// <summary>
    /// The repository field's real-world "git+" prefix (npm's own packument convention) stripped, then
    /// handed to <see cref="GitHubReleaseParsers.TryExtractOwnerRepo"/> and turned into that repo's
    /// release-page URL, the same shape <c>ChangelogUrlParsers.TryParseGitHubReleaseUrl</c> recognises so
    /// the existing release-link enrichment fetches the real text. An ssh-form or shorthand repository is
    /// a GitHub location but not a GitHub URL that parser accepts, and null is returned rather than
    /// guessed at (caller falls back to the homepage).
    /// </summary>
    public static string? TryBuildGitHubReleasesUrl(string? repositoryUrl)
    {
        if (string.IsNullOrWhiteSpace(repositoryUrl))
            return null;

        var trimmed = repositoryUrl.Trim();
        if (trimmed.StartsWith("git+", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[4..];

        return GitHubReleaseParsers.TryExtractOwnerRepo(trimmed) is { } ownerRepo
            ? $"https://github.com/{ownerRepo}/releases/latest"
            : null;
    }
}
