using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Settings;

namespace UltimateUpdater.ViewModels.Main;

// Changelog lookup for a row, including the npm release-notes fallback.
public partial class MainViewModel
{
    /// <summary>Opens the changelog text a source found for this row. Where only a release link is known and it is a GitHub or GitLab release page, a click-triggered fetch of the release body is tried first. Text still missing after that falls back to a small "open the vendor's page" confirmation instead of the big window.</summary>
    internal async Task ShowChangelogAsync(UpdateRowViewModel row)
    {
        if (!row.HasChangelog)
            return;

        // An npm row's button exists only on the strength of CanFetchChangelogOnClick (its registry enrichment never fills these fields, see NpmChangelogLookup), so this is the one place the click-triggered `npm view` runs, never during a scan or background enrichment.
        if (row.CanFetchChangelogOnClick
            && string.IsNullOrWhiteSpace(row.ChangelogText)
            && string.IsNullOrWhiteSpace(row.ChangelogUrl))
        {
            await TryFetchNpmChangelogAsync(row);
        }

        if (string.IsNullOrWhiteSpace(row.ChangelogText) && row.ChangelogUrl is { Length: > 0 } releaseUrl)
            await TryEnrichChangelogFromLinkAsync(row, releaseUrl);

        if (!string.IsNullOrWhiteSpace(row.ChangelogText))
        {
            var versionText = row.HasVersions ? row.AvailableVersion : null;
            ShowOwned(new ChangelogWindow(
                new ChangelogViewModel(row.Name, versionText, row.ChangelogText, row.ChangelogUrl, _logging)));
            return;
        }

        if (row.ChangelogUrl is not { Length: > 0 } linkUrl
            || !Uri.TryCreate(linkUrl, UriKind.Absolute, out var linkUri)
            || (linkUri.Scheme != Uri.UriSchemeHttp && linkUri.Scheme != Uri.UriSchemeHttps))
        {
            // A row whose button exists only because it might have something to fetch (npm) is told explicitly when the click found neither text nor a link, rather than the spinner just stopping.
            if (row.CanFetchChangelogOnClick)
            {
                var versionText = row.HasVersions ? row.AvailableVersion : null;
                ShowOwned(new ChangelogWindow(
                    new ChangelogViewModel(row.Name, versionText, Loc["ChangelogNone"], null, _logging)));
            }

            return;
        }

        var confirmed = Dialogs.Confirm(
            row.Name,
            string.Format(Loc["ChangelogNoTextDialogBody"], linkUri.Host),
            Loc["ChangelogOpenSite"],
            Loc["DialogCancel"]);

        if (confirmed)
            UriLauncher.LaunchDetached(linkUrl, _logging);
    }

    /// <summary>The npm lookup half. `npm view &lt;package&gt; homepage repository --json` names the repository and homepage; a GitHub repository becomes that repo's release-page URL and goes to the same release-link enrichment as above, so the notes come from one fetch path. A non-GitHub or absent repository falls back to the plain homepage link, without inventing text. Cached under the same EnrichmentCache key as <see cref="TryEnrichChangelogFromLinkAsync"/> (an empty, non-null cached ChangelogUrl means "tried this version, found nothing"), so a repeat click never shells out to npm again.</summary>
    internal async Task TryFetchNpmChangelogAsync(UpdateRowViewModel row)
    {
        await _enrichmentCache.LoadAsync();
        var cacheKey = EnrichmentCache.Key(row.Item.SourceId, row.Item.Id, row.Item.AvailableVersion);
        var hasCached = _enrichmentCache.TryGet(cacheKey, out var cached);

        string? url = hasCached ? cached.ChangelogUrl : null;

        if (url is null)
        {
            var found = await _npmChangelogLookup(row.Item.Id, CancellationToken.None);

            url = NpmChangelogLookup.TryBuildGitHubReleasesUrl(found.RepositoryUrl) ?? UsableHomepage(found.Homepage);

            // npm that could not be asked (offline, timeout, missing) is not "this package has no link":
            // nothing is remembered, so the next click asks again.
            if (found.Failed && url is null)
                return;

            _enrichmentCache.Set(cacheKey, new UpdateEnrichment(
                hasCached ? cached.PublishDate : null,
                hasCached ? cached.DownloadSize : null,
                hasCached ? cached.ProjectUrl : null,
                hasCached ? cached.AvailableVersion : null,
                hasCached ? cached.ChangelogBody : null,
                url ?? string.Empty,
                hasCached ? cached.Publisher : null));
            await Task.Run(_enrichmentCache.Save); // the whole cache, atomically: not on the UI thread
        }

        if (!string.IsNullOrWhiteSpace(url))
            row.ApplyEnrichment(null, null, changelogUrl: url);
    }

    /// <summary>A homepage npm reports is free-form text, not a validated link: only an absolute http(s) URL reaches the row (as in <see cref="ChangelogViewModel.OpenRelease"/>).</summary>
    private static string? UsableHomepage(string? homepage) =>
        Uri.TryCreate(homepage, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? homepage
            : null;

    /// <summary>The default implementation behind <see cref="_npmChangelogLookup"/>.</summary>
    private Task<NpmChangelogLookup.NpmChangelogSource> LookupNpmChangelogAsync(
        string packageName, CancellationToken cancellationToken) =>
        NpmChangelogLookup.LookupAsync(packageName, _logging, cancellationToken);
}
