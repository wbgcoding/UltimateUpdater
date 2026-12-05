using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using UltimateUpdater.Models;

namespace UltimateUpdater.Services.Sources.Windows;

/// <summary>
/// Tier A: Windows Update via the in-box WUApiLib COM API. Late-bound through
/// IDispatch so the app needs no COM reference or interop assembly; the API ships with Windows.
/// Searching works unelevated; DOWNLOADING/INSTALLING requires admin, so installs only ever run
/// inside the elevated worker. Only quality/driver/definition updates are offered; never feature
/// upgrades.
/// No uninstall: removing an installed Windows Update has no equivalent in this API and
/// would need a registry `UninstallString` fallback, which is out of scope for this app on principle;
/// an arbitrary registry command is not something to trust without knowing what it actually runs.
/// </summary>
public sealed class WindowsUpdateSource : IUpdateSource, IScanNoteSource
{
    private const string SearchCriteria = "IsInstalled=0 and IsHidden=0";

    /// <summary>The same search the other way round: what Windows Update itself counts as installed.</summary>
    private const string InstalledCriteria = "IsInstalled=1";

    /// <summary>How long one install search is reused. One batch of installs runs back to back, so a short
    /// window covers it without a hook into the worker; the search itself took 20 to 90 s per update in
    /// real logs, and the install lane starts every item of a batch within seconds of the last.</summary>
    internal static readonly TimeSpan SearchCacheLifetime = TimeSpan.FromMinutes(5);

    private readonly LoggingService _logging;
    private readonly IWindowsUpdateApi _api;
    private readonly TimeProvider _time;

    /// <summary>Installs of this source never overlap (the worker's install lane, and the one system-wide
    /// Windows Update installer), and the cached search owns COM objects an overlapping install must not
    /// see released, so the whole install is one critical section.</summary>
    private readonly SemaphoreSlim _installGate = new(1, 1);

    /// <summary>The install search kept for the next item of the batch, with the moment it was made.</summary>
    private (DateTimeOffset At, IWuSearchResult Result)? _searchCache;

    public WindowsUpdateSource(LoggingService logging)
        : this(logging, new ComWindowsUpdateApi(logging), TimeProvider.System)
    {
    }

    internal WindowsUpdateSource(LoggingService logging, IWindowsUpdateApi api, TimeProvider time)
    {
        _logging = logging;
        _api = api;
        _time = time;
    }

    public string Id => "windowsupdate";

    public UpdateCategory Category => UpdateCategory.SystemAndDrivers;

    public SourceTier Tier => SourceTier.A;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Type.GetTypeFromProgID("Microsoft.Update.Session") is not null);

    public async IAsyncEnumerable<UpdateItem> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The COM search is a long blocking call; keep it off the caller's thread. It only checks the token
        // between results, so Stop waits on the task rather than on the search: an abandoned search finishes
        // in the background and its fault, if any, is observed instead of going unnoticed.
        var search = Task.Run(() => Search(cancellationToken), cancellationToken);
        _ = search.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        ScanNote = null;
        var items = await search.WaitAsync(cancellationToken);

        var (offered, waiting) = SplitRestartPending(items);
        if (waiting.Count > 0)
        {
            _logging.Info($"windowsupdate: {waiting.Count} installed update(s) wait for a restart and are not offered again: "
                + string.Join(", ", waiting.Select(i => i.Name)));
            ScanNote = string.Format(LocalizationService.Instance[waiting.Count == 1
                ? "WindowsUpdateRestartPendingNoteOne" : "WindowsUpdateRestartPendingNote"], waiting.Count);
        }

        // The search can still list an update Windows Update itself already counts as installed (the offer
        // lags behind a finished install), and the table then offers it for an install that has nothing to
        // do. Only when something is offered is the installed list read, a local lookup.
        if (offered.Count > 0)
        {
            // No WaitAsync here, unlike the main search: this lookup is local, the COM calls check the token
            // between them, and an abandoned task would keep a COM session alive behind a finished scan.
            var installedIds = await Task.Run(() => ReadInstalledIds(cancellationToken), cancellationToken);
            offered = DropInstalled(offered, installedIds, out var dropped);
            if (dropped.Count > 0)
            {
                _logging.Info($"windowsupdate: {dropped.Count} offered update(s) are already installed and not shown: "
                    + string.Join(", ", dropped.Select(i => i.Name)));
            }
        }

        foreach (var item in offered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    /// <summary>The GUIDs Windows Update lists as installed, each with its highest installed revision. A failing
    /// lookup is no answer: it returns an empty map so the scan keeps every offered row (the install itself then
    /// settles it).</summary>
    internal Dictionary<string, int> ReadInstalledIds(CancellationToken cancellationToken)
    {
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var installed = _api.Search(InstalledCriteria, cancellationToken, offline: true);
            foreach (var update in installed.Updates)
            {
                if (!ids.TryGetValue(update.UpdateId, out var known) || update.Revision > known)
                    ids[update.UpdateId] = update.Revision;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            _logging.Warn($"windowsupdate: could not read the installed updates, offered rows are kept: {ex.Message}");
            ids.Clear();
        }

        return ids;
    }

    /// <summary>Splits off the offered rows whose update GUID is installed at the offered revision or a newer one.
    /// A newer revision of an installed GUID stays offered: Defender definitions, for one, keep their GUID and only
    /// raise the revision, so a GUID-only match would hide every new definition update.</summary>
    internal static List<UpdateItem> DropInstalled(List<UpdateItem> offered, IReadOnlyDictionary<string, int> installedIds, out List<UpdateItem> dropped)
    {
        dropped = offered.Where(i =>
            installedIds.TryGetValue(ExtractUpdateId(i.Id), out var installedRevision)
            && ExtractRevision(i.Id) is { } offeredRevision
            && installedRevision >= offeredRevision).ToList();
        return dropped.Count == 0 ? offered : offered.Except(dropped).ToList();
    }

    /// <summary>Localized note about the last scan: how many installed updates only wait for a restart.</summary>
    public string? ScanNote { get; private set; }

    /// <summary>
    /// An update that is installed but needs a restart to finish still reports IsInstalled=0 until that
    /// restart, so the search lists it again and the table offered it for a second install. Windows marks
    /// exactly those with RebootRequired (an update not installed yet has it false; one that must restart
    /// BEFORE it installs says so through its installation behaviour, not here), so they are held back.
    /// </summary>
    internal static (List<UpdateItem> Offered, List<UpdateItem> Waiting) SplitRestartPending(IEnumerable<UpdateItem> items)
    {
        var offered = new List<UpdateItem>();
        var waiting = new List<UpdateItem>();
        foreach (var item in items)
            (item.Meta.TryGetValue("rebootRequired", out var reboot) && reboot == "true" ? waiting : offered).Add(item);
        return (offered, waiting);
    }

    public Task InstallAsync(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
    {
        if (!ElevationService.IsElevated)
            throw new InvalidOperationException("Windows Update installs require elevation.");

        return Task.Run(() => Install(item, progress, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// No COM call of its own: Description/MoreInfoUrls were already captured into Meta during the scan
    /// (see Search/TryMapUpdate); a fresh WUA session plus a full re-search per row here, the only way to
    /// look an update up again by id, would have multiplied the scan's own cost by the row count.
    /// </summary>
    public Task<UpdateEnrichment?> EnrichAsync(UpdateItem item, CancellationToken cancellationToken)
    {
        item.Meta.TryGetValue("description", out var description);
        item.Meta.TryGetValue("moreInfoUrl", out var moreInfoUrl);

        if (description is null && moreInfoUrl is null)
            return Task.FromResult<UpdateEnrichment?>(null);

        var body = description is null ? null : ChangelogFormatter.Strip(description);
        return Task.FromResult<UpdateEnrichment?>(new UpdateEnrichment(null, null, ChangelogBody: body, ChangelogUrl: moreInfoUrl));
    }

    /// <summary>
    /// The search. A COM failure here PROPAGATES: catching it and returning an empty list would let the
    /// orchestrator read it as a clean scan, so a Windows Update service that is broken or switched off
    /// would look exactly like a machine with nothing to install. A source that cannot answer must
    /// say so (the pill goes red), never report "nothing found".
    /// </summary>
    private List<UpdateItem> Search(CancellationToken cancellationToken)
    {
        var results = new List<UpdateItem>();

        // Every RCW this method creates, released in reverse order; releasing only the session would leave
        // a scan's searcher/result/collection/update/identity objects to accumulate for the app's lifetime.
        using var com = new ComScope();

        var session = com.Track(CreateComObject("Microsoft.Update.Session"))
            ?? throw new InvalidOperationException("Windows Update session unavailable.");

        var searcher = com.Track(Invoke(session, "CreateUpdateSearcher"))
            ?? throw new InvalidOperationException("Windows Update searcher unavailable.");

        var searchResult = com.Track(Invoke(searcher, "Search", SearchCriteria))
            ?? throw new InvalidOperationException("Windows Update search returned nothing at all.");

        var updates = com.Track(GetProperty(searchResult, "Updates"));
        var count = Convert.ToInt32(GetProperty(updates, "Count") ?? 0);

        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var update = com.Track(InvokeGetItem(updates, i));
            if (update is null)
                continue;

            var item = TryMapUpdate(update, com);
            if (item is not null)
                results.Add(item);
        }

        return results;
    }

    internal UpdateItem? TryMapUpdate(object update, ComScope com)
    {
        try
        {
            var title = GetProperty(update, "Title") as string ?? string.Empty;
            if (title.Length == 0)
                return null;

            var (categoryIds, categoriesReadSuccessfully) = GetCategoryIds(update, com);

            // Feature upgrades are explicitly out of scope; they are not what this tool installs.
            if (IsFeatureUpgrade(categoryIds, categoriesReadSuccessfully))
                return null;

            var identity = com.Track(GetProperty(update, "Identity"));
            var updateId = GetProperty(identity, "UpdateID") as string ?? title;
            var revision = Convert.ToInt32(GetProperty(identity, "RevisionNumber") ?? 0);

            // Windows Update classifies its own updates; that verdict is kept as it comes. But WUA
            // frequently leaves MsrcSeverity blank on cumulative/dynamic security updates even though
            // they carry the "Security Updates" classification; a missing rating is not the same as a
            // low one, so a security update with no severity is still marked critical. The identifier
            // table the other sources use is never consulted here (SecurityRelevance).
            var severity = GetProperty(update, "MsrcSeverity") as string;
            var isCritical = SecurityRelevance.IsCriticalSeverity(severity)
                || (string.IsNullOrEmpty(severity) && categoryIds.Contains(SecurityUpdatesCategoryId));

            var meta = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(severity))
                meta["msrcSeverity"] = severity;
            if (GetProperty(update, "RebootRequired") is bool reboot && reboot)
                meta["rebootRequired"] = "true";

            // Captured here, off the same COM object already open for Title/Categories/severity above;
            // EnrichAsync then reads these straight out of Meta with no COM call of its own: WUA has no
            // "get update by id" lookup, so a per-row query would need a fresh session and a full search
            // for every item.
            if (GetProperty(update, "Description") is string description && !string.IsNullOrWhiteSpace(description))
                meta["description"] = description;
            if (ReadFirstMoreInfoUrl(update, com) is { } moreInfoUrl)
                meta["moreInfoUrl"] = moreInfoUrl;

            if (IsDriverUpdate(update))
            {
                meta["isDriverUpdate"] = "true";
                if (ReadDriverManufacturer(update) is { } manufacturer && !string.IsNullOrWhiteSpace(manufacturer))
                    meta["driverManufacturer"] = manufacturer;
            }

            return new UpdateItem
            {
                Id = $"{updateId}:{revision}",
                SourceId = Id,
                Category = Category,
                Name = title,
                InstalledVersion = null,
                // WUApiLib never reports a version number itself. Most titles carry one right after
                // "Version" or "Driver" ("... Version 32.0.15.6094"), so take that before falling back to
                // the KB number (the one identifier every title has) rather than showing nothing at all.
                AvailableVersion = VersionFromTitle(title) ?? ExtractKbNumber(title),
                IsCritical = isCritical,
                // Windows Update is one of the few sources that knows the size and date up front.
                DownloadSize = DownloadSizeFor(categoryIds, ReadDownloadSize(update)),
                PublishDate = ReadDeploymentTime(update),
                Meta = meta,
            };
        }
        catch (COMException ex)
        {
            // one unreadable update must not abort the whole search
            _logging.Warn($"windowsupdate: skipped an update whose properties could not be read (HRESULT 0x{ex.HResult:X8}).");
            return null;
        }
    }

    /// <summary>
    /// Windows' "Upgrades" category, identified by its stable id. Category NAMES are localized, so
    /// testing them only ever worked on an English or German system; anywhere else a feature upgrade
    /// would have shown up as an ordinary update and been installed, which this source must never do.
    /// </summary>
    private const string UpgradesCategoryId = "3689bdc8-b205-4af4-8d4a-a63924c5e9d5";

    /// <summary>Microsoft's stable classification id for "Security Updates" (not localized).</summary>
    private const string SecurityUpdatesCategoryId = "0fa1201d-4330-4fa8-8ae9-b877473b6441";

    /// <summary>Microsoft's stable classification id for "Definition Updates" (not localized): Defender
    /// signature updates, whose MaxDownloadSize is measured to overstate the real download by two to
    /// three orders of magnitude (a 1.5 GB report on a host where every such update actually transfers a
    /// few MB), so their size is treated as unknown rather than shown wrong.</summary>
    private const string DefinitionUpdatesCategoryId = "e0789628-ce08-4437-be74-2495b842f43b";

    /// <summary>WUA's IWindowsDriverUpdate.Type value; the only Type that carries a DriverManufacturer.</summary>
    private const int DriverUpdateType = 2;

    /// <summary>Last-resort version fallback: every WU title carries a KB number even when it has no
    /// version string of its own.</summary>
    private static readonly Regex KbNumberPattern = new(@"KB\d{5,8}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex TitleVersionPattern = new(
        @"\b(?:Version|Driver)\s+v?(\d{1,9}(?:\.\d{1,9}){1,3})\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    /// <summary>A driver title's own shape, "Vendor - Class - 31.0.15.5222": the version is its last part.</summary>
    private static readonly Regex DriverTitleVersionPattern = new(
        @"\s-\s+v?(\d{1,9}(?:\.\d{1,9}){1,3})\s*$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    /// <summary>The dotted version a Windows Update title names right after "Version" or "Driver", or as
    /// the last part of a driver title ("NVIDIA - Display - 31.0.15.5222"); a date or a build number
    /// elsewhere in the title ("2024.05 Cumulative Update", "(KB5039212)") is no version, which is why the
    /// shared first-number scan is not used here.</summary>
    internal static string? VersionFromTitle(string title)
    {
        var match = TitleVersionPattern.Match(title);
        if (!match.Success)
            match = DriverTitleVersionPattern.Match(title);

        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? ExtractKbNumber(string title)
    {
        var match = KbNumberPattern.Match(title);
        return match.Success ? match.Value : null;
    }

    /// <summary>MoreInfoUrls is a COM string collection; own try/catch so a malformed/empty collection
    /// only loses the changelog link, not the whole row (same reasoning as GetCategoryIds below). Passed
    /// through <see cref="UrlSafety.SafeHttpUrl"/>; a WSUS server is a configurable update source, not
    /// something this app controls.</summary>
    private static string? ReadFirstMoreInfoUrl(object update, ComScope com)
    {
        try
        {
            var urls = com.Track(GetProperty(update, "MoreInfoUrls"));
            var count = Convert.ToInt32(GetProperty(urls, "Count") ?? 0);
            var url = count > 0 ? InvokeGetItem(urls, 0) as string : null;

            return UrlSafety.SafeHttpUrl(url);
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static (HashSet<string> Ids, bool ReadSuccessfully) GetCategoryIds(object update, ComScope com)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var categories = com.Track(GetProperty(update, "Categories"));
            var count = Convert.ToInt32(GetProperty(categories, "Count") ?? 0);
            for (var i = 0; i < count; i++)
            {
                var category = com.Track(InvokeGetItem(categories, i));
                if (GetProperty(category, "CategoryID") is string categoryId)
                    ids.Add(categoryId.Trim('{', '}'));
            }

            return (ids, true);
        }
        catch (COMException)
        {
            return (ids, false);
        }
    }

    /// <summary>
    /// Matched by the Upgrades category id, which is not localized; unreadable categories count as an
    /// upgrade (fail closed): "unknown" is never treated as "safe".
    /// </summary>
    internal static bool IsFeatureUpgrade(HashSet<string> categoryIds, bool categoriesReadSuccessfully) =>
        categoryIds.Contains(UpgradesCategoryId) || !categoriesReadSuccessfully;

    /// <summary>Reverses the scan's own `$"{updateId}:{revision}"` (TryMapUpdate) back to the GUID alone.
    /// The revision segment is always a plain integer with no colon of its own, so the LAST colon is
    /// always the right split point even when the GUID (or the title it falls back to) contains one.</summary>
    private static string ExtractUpdateId(string itemId)
    {
        var separatorIndex = itemId.LastIndexOf(':');
        return separatorIndex < 0 ? itemId : itemId[..separatorIndex];
    }

    /// <summary>The revision the original scan saw: the "moved to a different revision" log line and the "already installed" rule use it.</summary>
    private static int? ExtractRevision(string itemId)
    {
        var separatorIndex = itemId.LastIndexOf(':');
        return separatorIndex >= 0 && int.TryParse(itemId[(separatorIndex + 1)..], out var revision)
            ? revision
            : null;
    }

    /// <summary>orcSucceeded, the only result code that means this update is installed.</summary>
    private const int OperationResultSucceeded = 2;

    /// <summary>orcSucceededWithErrors; an AGGREGATE verdict over the batch, not a per-update one.</summary>
    private const int OperationResultSucceededWithErrors = 3;

    /// <summary>Internal so a test can drive the install logic through a fake <see cref="IWindowsUpdateApi"/>;
    /// the public path is <see cref="InstallAsync"/>, which insists on elevation first.</summary>
    internal void Install(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
    {
        _installGate.Wait(cancellationToken);
        try
        {
            InstallLocked(item, progress, cancellationToken);
        }
        catch (Exception ex) when (ex is TargetInvocationException or NullReferenceException)
        {
            // A late-bound call that failed inside Windows Update: the caller sees the COM error, not the wrapper.
            throw AsComError(ex);
        }
        catch (WuOperationStillRunningException)
        {
            // The agent still works on the update the cached search handed out. The next install of the batch
            // must not reuse that search: it searches afresh and sees the state the agent ends up in. The old
            // result is dropped without being disposed, the background job still holds its COM objects and
            // the finalizers release them once it ends.
            _searchCache = null;
            throw;
        }
        finally
        {
            _installGate.Release();
        }
    }

    private void InstallLocked(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
    {
        var wantedUpdateId = ExtractUpdateId(item.Id);

        // One search serves every update of a batch (see SearchForInstall). Windows Update re-evaluates
        // continuously, so the revision it reports can differ from the one the scan saw a moment ago without
        // the update actually being gone (WindowsUpdateMatching). Matching stays on the GUID alone; only its
        // absence means the update is gone from the offer.
        var search = SearchForInstall(forceFresh: false, cancellationToken, out var fromCache);
        var chosenRevision = PickRevision(search, wantedUpdateId);

        // A miss in a REUSED search may only mean the offer changed since it ran: look again once, fresh.
        // A miss in a search that was just made is final.
        if (chosenRevision is null && fromCache)
        {
            _logging.Info($"windowsupdate: '{wantedUpdateId}' is not in the cached search, searching again.");
            search = SearchForInstall(forceFresh: true, cancellationToken, out _);
            chosenRevision = PickRevision(search, wantedUpdateId);
        }

        if (chosenRevision is null)
        {
            // Gone from the offer is not always a failure: an update that finished a moment ago (an earlier
            // run, a stale row, another tool) is simply installed, which is what the user wanted.
            if (IsAlreadyInstalled(wantedUpdateId, ExtractRevision(item.Id), cancellationToken))
            {
                _logging.Info($"windowsupdate: '{wantedUpdateId}' is already installed, nothing to do.");
                progress.Report(new Models.InstallProgress { PercentComplete = 100, StatusText = item.Name });
                return;
            }

            throw new InvalidOperationException($"Update '{item.Id}' is no longer offered.");
        }

        var scannedRevision = ExtractRevision(item.Id);
        if (chosenRevision != scannedRevision)
        {
            _logging.Info(
                $"windowsupdate: '{wantedUpdateId}' moved from revision {scannedRevision} " +
                $"to {chosenRevision} between scan and install, installing the current revision.");
        }

        var chosen = search.Updates.First(c =>
            string.Equals(c.UpdateId, wantedUpdateId, StringComparison.OrdinalIgnoreCase)
            && c.Revision == chosenRevision);

        _api.AcceptEula(chosen);

        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(new Models.InstallProgress { PercentComplete = 10, StatusText = item.Name });

        _api.Download(chosen, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(new Models.InstallProgress { PercentComplete = 60, StatusText = item.Name });

        var outcome = _api.Install(chosen, cancellationToken);

        progress.Report(new Models.InstallProgress
        {
            PercentComplete = 100,
            StatusText = item.Name,
            RebootRequired = outcome.RebootRequired,
        });
    }

    private static int? PickRevision(IWuSearchResult search, string wantedUpdateId) =>
        WindowsUpdateMatching.PickInstallTarget(wantedUpdateId, search.Updates.Select(c => (c.UpdateId, c.Revision)).ToList());

    /// <summary>
    /// The install search, reused for <see cref="SearchCacheLifetime"/> so a batch of updates pays for ONE
    /// search instead of one per update. The cache owns the result (and its COM objects): they are released
    /// when a fresh search replaces them, never while an install can still hold an update from them
    /// (<see cref="_installGate"/>). A failing search leaves the old cache as it was.
    /// </summary>
    private IWuSearchResult SearchForInstall(bool forceFresh, CancellationToken cancellationToken, out bool fromCache)
    {
        var now = _time.GetUtcNow();
        if (!forceFresh && _searchCache is { } cached && now - cached.At < SearchCacheLifetime)
        {
            fromCache = true;
            return cached.Result;
        }

        var fresh = _api.Search(SearchCriteria, cancellationToken);
        var previous = _searchCache;
        _searchCache = (now, fresh);
        previous?.Result.Dispose();

        fromCache = false;
        return fresh;
    }

    /// <summary>Whether Windows Update itself lists the update as installed at the wanted revision or a newer one
    /// (an older installed revision of the same GUID is not the update the row asked for). A row without a
    /// revision falls back to the GUID alone. A search that fails here is not an answer: it counts as "not
    /// installed" so the caller keeps its original failure.</summary>
    private bool IsAlreadyInstalled(string updateId, int? wantedRevision, CancellationToken cancellationToken)
    {
        try
        {
            using var installed = _api.Search(InstalledCriteria, cancellationToken, offline: true);
            return WindowsUpdateMatching.PickInstallTarget(
                updateId, installed.Updates.Select(c => (c.UpdateId, c.Revision)).ToList()) is { } installedRevision
                && (wantedRevision is not { } wanted || installedRevision >= wanted);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            _logging.Warn($"windowsupdate: could not check whether '{updateId}' is already installed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// IUpdateInstaller.IsBusy means the shared, system-wide Windows Update installer object is already
    /// running someone else's job; starting our own Install on top of that fails outright instead of
    /// queuing behind it (matches a real-world "result code 5" report). Five 15-second backoffs before giving
    /// up: long enough for a short-lived system scan, short enough not to hang a queued batch forever.
    /// </summary>
    internal static void WaitWhileBusy(object installer, CancellationToken cancellationToken)
    {
        const int maxAttempts = 5;
        for (var attempt = 0; attempt < maxAttempts && GetProperty(installer, "IsBusy") is true; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // WaitHandle.WaitOne, not Thread.Sleep: a Stop during this wait must not sit unnoticed for
            // up to the full 15 seconds; WaitOne returns the moment the token is signalled.
            cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (GetProperty(installer, "IsBusy") is true)
            throw new InvalidOperationException("Windows Update is still busy with another operation.");
    }

    /// <summary>
    /// The batch verdict alone is not an answer for the ONE update in it: every code except
    /// orcSucceededWithErrors would otherwise be thrown as a bare number with no HRESULT. So
    /// <c>GetUpdateResult(0)</c> (the one update actually in the collection) is read for EVERY code short
    /// of orcSucceeded, and its own result code plus HRESULT are what the exception reports. The code's
    /// English name is spelled out in the exception text itself; that text stays English end to end
    /// (raw text and exceptions stay English); InstallErrorExplainer builds the translated summary line
    /// from this same text.
    /// </summary>
    internal static void VerifySucceeded(object? operationResult, ComScope com, string stage)
    {
        var resultCode = Convert.ToInt32(GetProperty(operationResult, "ResultCode") ?? 0);
        if (resultCode == OperationResultSucceeded)
            return;

        object? single;
        try
        {
            // Exactly one update was added to the collection, so index 0 is it.
            single = com.Track(Invoke(operationResult!, "GetUpdateResult", 0));
        }
        catch (COMException)
        {
            single = null;
        }

        if (single is null)
        {
            throw new InvalidOperationException(
                $"Windows Update {stage} returned result code {resultCode} ({ResultCodeName(resultCode)}).");
        }

        var singleCode = Convert.ToInt32(GetProperty(single, "ResultCode") ?? 0);
        var hresult = Convert.ToInt32(GetProperty(single, "HResult") ?? 0);

        if (singleCode == OperationResultSucceeded && hresult == 0)
            return;

        throw new InvalidOperationException(
            $"Windows Update {stage} returned result code {singleCode} ({ResultCodeName(singleCode)}), HRESULT 0x{hresult:X8}.");
    }

    /// <summary>WUA's own six install states (orcNotStarted..orcAborted); English, see VerifySucceeded.</summary>
    private static string ResultCodeName(int code) => code switch
    {
        OperationResultSucceeded => "succeeded",
        OperationResultSucceededWithErrors => "succeeded with errors",
        0 => "not started",
        1 => "in progress",
        4 => "failed",
        5 => "aborted",
        _ => "unknown",
    };

    /// <summary>MaxDownloadSize is a COM decimal; a missing or unreadable value simply means "unknown".</summary>
    private static long? ReadDownloadSize(object update)
    {
        try
        {
            return GetProperty(update, "MaxDownloadSize") is { } size and not 0 ? Convert.ToInt64(size) : null;
        }
        catch (Exception ex) when (ex is COMException or OverflowException or InvalidCastException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Pure decision so it is testable without COM: a Definition Update's own reported size is
    /// discarded, and so is any size above <see cref="PlausibleDownloadSizeLimit"/>; every other update keeps
    /// whatever <see cref="ReadDownloadSize"/> found.</summary>
    internal static long? DownloadSizeFor(HashSet<string> categoryIds, long? rawSize) =>
        categoryIds.Contains(DefinitionUpdatesCategoryId) || rawSize > PlausibleDownloadSizeLimit ? null : rawSize;

    /// <summary>A cumulative update's MaxDownloadSize adds up every payload variant it could ship (seen as
    /// 90 GB for a monthly security update whose real transfer is a few GB). Feature upgrades never reach
    /// this source, so anything above this is that sum, not a download.</summary>
    private const long PlausibleDownloadSizeLimit = 8L * 1024 * 1024 * 1024;

    /// <summary>Whether WUA classifies this update as a driver (IWindowsDriverUpdate); an unreadable
    /// Type means "not a driver update" rather than aborting the whole row.</summary>
    private static bool IsDriverUpdate(object update)
    {
        try
        {
            return GetProperty(update, "Type") is { } typeValue && Convert.ToInt32(typeValue) == DriverUpdateType;
        }
        catch (Exception ex) when (ex is COMException or OverflowException or InvalidCastException or FormatException)
        {
            return false;
        }
    }

    /// <summary>DriverManufacturer only exists on a driver update; call only after <see cref="IsDriverUpdate"/>
    /// confirms that, same pattern as the other optional COM reads above.</summary>
    private static string? ReadDriverManufacturer(object update)
    {
        try
        {
            return GetProperty(update, "DriverManufacturer") as string;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>When the update was last changed in the catalogue; the closest thing to a publish date.</summary>
    private static DateTimeOffset? ReadDeploymentTime(object update)
    {
        try
        {
            return GetProperty(update, "LastDeploymentChangeTime") is DateTime time
                ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc))
                : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    internal static object? CreateComObject(string progId)
    {
        var type = Type.GetTypeFromProgID(progId);
        return type is null ? null : Activator.CreateInstance(type);
    }

    // InvokeMember reports an exception thrown by the COM callee wrapped in a TargetInvocationException.
    // Every catch (COMException) below is written for the COM error itself, so the wrapper is removed here,
    // once, and any other wrapped exception keeps propagating unchanged.
    internal static object? Invoke(object target, string method, params object?[] args) =>
        Unwrapped(() => target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args));

    internal static object? GetProperty(object? target, string property) =>
        target is null ? null : Unwrapped(() => target.GetType().InvokeMember(property, BindingFlags.GetProperty, null, target, null));

    internal static void SetProperty(object target, string property, object value) =>
        Unwrapped(() => target.GetType().InvokeMember(property, BindingFlags.SetProperty, null, target, [value]));

    /// <summary>WUApiLib collections expose an indexer named "Item".</summary>
    internal static object? InvokeGetItem(object? collection, int index) =>
        collection is null ? null : Unwrapped(() => collection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, collection, [index]));

    private static object? Unwrapped(Func<object?> lateBoundCall)
    {
        try
        {
            return lateBoundCall();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            var inner = AsComError(ex.InnerException);
            if (ReferenceEquals(inner, ex.InnerException))
                ExceptionDispatchInfo.Capture(inner).Throw();

            throw inner;
        }
    }

    /// <summary>E_POINTER, which the runtime hands to the caller as a <see cref="NullReferenceException"/>.</summary>
    internal const int PointerError = unchecked((int)0x80004003);

    /// <summary>
    /// The error of a late-bound call that a callee reported: unwrapped from its <see cref="TargetInvocationException"/>
    /// and, for the runtime's <see cref="NullReferenceException"/> for E_POINTER, turned back into the
    /// <see cref="COMException"/> it was, so every catch written for a COM error sees it and the error text
    /// carries the code the explainer looks up. Anything else comes back unchanged.
    /// </summary>
    internal static Exception AsComError(Exception error)
    {
        var inner = error is TargetInvocationException { InnerException: { } wrapped } ? wrapped : error;
        if (inner is not NullReferenceException)
            return inner;

        var text = inner.Message.Contains("0x80004003", StringComparison.OrdinalIgnoreCase)
            ? inner.Message
            : $"{inner.Message} (0x80004003 (E_POINTER))";
        return new COMException(text, PointerError);
    }

    private static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
            Marshal.FinalReleaseComObject(comObject);
    }

    /// <summary>
    /// Holds every COM object one call created and releases them in reverse order of creation. WUApiLib
    /// hands back a fresh RCW for each searcher, result, collection, update and identity; releasing only
    /// the session would leak the rest for as long as the app runs. Non-COM values may be tracked too; <see cref="Release"/> ignores them.
    /// </summary>
    internal sealed class ComScope : IDisposable
    {
        private readonly List<object> _tracked = [];

        // WUA can hand back the SAME RCW (one shared wrapper per COM identity) for more than one call;
        // GetCategoryIds sees this across categories shared between updates. Tracking by reference
        // identity, never Equals, keeps a duplicate reference from being released twice: the second
        // Marshal.FinalReleaseComObject on an already-released RCW throws InvalidComObjectException, which
        // would fail the whole scan rather than just one item.
        private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);

        public object? Track(object? comObject)
        {
            if (comObject is not null && _seen.Add(comObject))
                _tracked.Add(comObject);

            return comObject;
        }

        /// <summary>Test seam only: a real COM object is not available in a unit test, so the property
        /// under test is "the same reference is only ever queued for release once", observed here rather
        /// than through Marshal.FinalReleaseComObject itself.</summary>
        internal int TrackedCount => _tracked.Count;

        public void Dispose()
        {
            for (var i = _tracked.Count - 1; i >= 0; i--)
                Release(_tracked[i]);

            _tracked.Clear();
        }
    }
}
