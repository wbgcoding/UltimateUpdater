using System.IO;
using System.Runtime.CompilerServices;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.Sources.Windows;

/// <summary>
/// Tier A: winget. Two scan paths, both driving the system winget (always current, nothing bundled):
/// 1. the `winget upgrade` CLI table, parsed defensively (see WingetUpgradeParser), is the authority
/// because the PowerShell module misses packages winget's own upgrade list shows;
/// 2. the official Microsoft.WinGet.Client module (structured, locale-independent objects) is the
/// fallback when the CLI cannot be started.
/// The winget COM API is not used: an unpackaged, unelevated process cannot marshal its objects, and
/// the in-proc alternative is far slower and misses results.
/// Installs always run through winget itself, so its manifest hash verification is untouched.
/// </summary>
public sealed partial class WingetSource : IUpdateSource, IFreshInstallSource, IScanNoteSource
{
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ShowTimeout = ExternalCallTimeouts.Long;

    private readonly LoggingService _logging;

    public WingetSource(LoggingService logging)
    {
        _logging = logging;
    }

    public string Id => "winget";

    /// <summary>Meta key holding the winget source the scan found the package in.</summary>
    public const string SourceMetaKey = "wingetSource";

    private static readonly System.Text.RegularExpressions.Regex SourceNamePattern =
        new(@"\A[A-Za-z0-9._-]{1,64}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The source to pin an install to, or null for none. The name comes from scan output and a cache, and
    /// this also runs in the elevated worker: only a plain name (never option-shaped) reaches winget, as its
    /// own argument, never inside a shell string.
    /// </summary>
    internal static string? SafeSource(UpdateItem item) =>
        item.Meta.TryGetValue(SourceMetaKey, out var name) && IsSafeSourceName(name) ? name : null;

    /// <summary>A plain source name: letters, digits, dot, dash and underscore, never option-shaped.</summary>
    internal static bool IsSafeSourceName(string name) =>
        SourceNamePattern.IsMatch(name) && ProcessRunner.IsSafePositionalArgument(name);

    private static IEnumerable<string> SourceArguments(string? source) =>
        source is null ? [] : ["--source", source];

    /// <summary>Set when a scan had to leave out rows whose shortened Id could not be completed.</summary>
    public string? ScanNote { get; private set; }

    private int _unresolvedShortIds;

    public UpdateCategory Category => UpdateCategory.Software;

    public SourceTier Tier => SourceTier.A;

    /// <summary>The only source with a proven version-pinned install path
    /// (<see cref="VersionPinnedInstallArguments"/>, already exercised inside the retry ladder below).</summary>
    public bool SupportsVersionPinning => true;

    /// <summary>The first rung of the install ladder, the command every upgrade starts with.</summary>
    public string? DescribeInstall(UpdateItem item) =>
        InstallCommandText.Join("winget", InstallArguments(item.Id, SafeSource(item)));

    public bool DescribesCommand => true;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ProcessRunner.Exists("winget"));

    public async IAsyncEnumerable<UpdateItem> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The CLI is the authority, NOT the PowerShell module; the module misses packages winget's own
        // upgrade list shows.
        IReadOnlyList<WingetUpgradeEntry>? entries = null;
        _unresolvedShortIds = 0;
        ScanNote = null;

        try
        {
            entries = await ScanViaCliAsync(cancellationToken);
        }
        catch (TimeoutException)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            _logging.Info($"winget: CLI unavailable ({ex.Message}); trying the PowerShell module.");
        }

        entries ??= await ScanViaModuleAsync(cancellationToken)
                    ?? throw new InvalidOperationException("winget: neither the CLI nor the PowerShell module could be read.");

        if (_unresolvedShortIds > 0)
            ScanNote = LocalizationService.Instance["WingetShortIdNote"];

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            yield return new UpdateItem
            {
                Id = entry.Id,
                SourceId = Id,
                Category = Category,
                Name = entry.Name,
                InstalledVersion = NormalizeVersion(entry.InstalledVersion),
                AvailableVersion = NormalizeVersion(entry.AvailableVersion),
                IsCritical = SecurityRelevance.IsSecurityRelevant(entry.Id, entry.Name),
                Meta = entry.Source is { Length: > 0 } scanSource
                    ? new Dictionary<string, string> { [SourceMetaKey] = scanSource }
                    : new Dictionary<string, string>(),
            };
        }
    }

    /// <summary>Test seam: answers every winget call of the install and re-query paths from the argument list
    /// instead of starting the real tool.</summary>
    internal Func<IReadOnlyList<string>, Task<ProcessResult>>? RunOverride { get; set; }

    private Task<ProcessResult> RunQueryAsync(
        IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
        RunOverride is { } run ? run(arguments) : ProcessRunner.RunAsync("winget", arguments, timeout, cancellationToken);

    /// <summary>
    /// `winget show --id &lt;id&gt; --exact` for the release date (see
    /// <see cref="WingetUpgradeParser.ParseShowReleaseDate"/>; this output has no installer size). Runs
    /// only AFTER the scan, one row at a time on the shared enrichment gate
    /// (<c>MainViewModel.EnrichAllAsync</c>), never during it: a `winget show` per row while scanning would
    /// multiply the scan's cost by the row count. Best effort: no manifest date, an unrecognised locale, or
    /// the command failing all return null rather than throwing.
    /// </summary>
    public async Task<UpdateEnrichment?> EnrichAsync(UpdateItem item, CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsSafePositionalArgument(item.Id, allowCmdMetacharacters: true))
            return null;

        ProcessResult result;
        try
        {
            result = await RunQueryAsync(ShowArguments(item.Id, SafeSource(item)), ShowTimeout, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            _logging.Warn($"{Id}: enrichment for '{item.Id}' failed: {ex.Message}");
            return null;
        }

        if (result.TimedOut || result.ExitCode != 0)
            return null;

        var date = WingetUpgradeParser.ParseShowReleaseDate(result.StandardOutput);
        var (changelogBody, changelogUrl) = WingetUpgradeParser.ParseShowReleaseNotes(result.StandardOutput);
        if (date is null && changelogBody is null && changelogUrl is null)
            return null;

        return new UpdateEnrichment(date, null, ChangelogBody: changelogBody, ChangelogUrl: changelogUrl);
    }

    /// <summary>`winget show` for exactly this id. Read-only; the answer decides whether the reinstall flow
    /// may remove anything at all, so every failure (a bad id, a timeout, no winget) reads as "no".</summary>
    public async Task<bool> CanFetchAsync(UpdateItem item, CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsSafePositionalArgument(item.Id, allowCmdMetacharacters: true))
            return false;

        try
        {
            var result = await RunQueryAsync(ShowArguments(item.Id, SafeSource(item)), ShowTimeout, cancellationToken);
            return !result.TimedOut && result.ExitCode == 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            _logging.Warn($"winget: could not look up '{item.Id}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Pinned to the row's source like every install call: with one broken extra source winget fails every
    /// unpinned `show`, which would refuse every reinstall and empty every enrichment.
    /// </summary>
    internal static IReadOnlyList<string> ShowArguments(string packageId, string? source = null) =>
        ["show", "--id", packageId, "--exact", .. SourceArguments(source), "--disable-interactivity", "--accept-source-agreements"];

    private static void Report(IProgress<InstallProgress> progress, string name, string segment)
    {
        if (ProgressParser.ToInstallProgress(segment, name) is { } update)
            progress.Report(update);
    }

    /// <summary>Test seam for <see cref="ElevationService.IsElevatedWorkerProcess"/>, which is fixed per process.</summary>
    internal bool RunsInElevatedWorker { get; init; } = ElevationService.IsElevatedWorkerProcess;

    /// <summary>
    /// Returns null when the module path is unusable, so the caller can fall back. Never used in the elevated worker:
    /// Windows PowerShell appends the user's own module folder to its module path and would import
    /// Microsoft.WinGet.Client from there with administrator rights (the service-started worker has no consent
    /// prompt in front of it), so the worker reads winget through its verified CLI only.
    /// </summary>
    internal async Task<IReadOnlyList<WingetUpgradeEntry>?> ScanViaModuleAsync(CancellationToken cancellationToken)
    {
        if (RunsInElevatedWorker)
            return null;

        // Windows PowerShell writes to a redirected pipe in the OEM code page, which would garble any
        // non-ASCII package name before it reaches the UTF-8 reader.
        const string script =
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
            "$ErrorActionPreference='Stop'; " +
            "Import-Module Microsoft.WinGet.Client; " +
            "Get-WinGetPackage | Where-Object { $_.IsUpdateAvailable } | " +
            "ForEach-Object { [pscustomobject]@{ Id=$_.Id; Name=$_.Name; " +
            "InstalledVersion=$_.InstalledVersion; AvailableVersion=($_.AvailableVersions | Select-Object -First 1); " +
            "Source=$_.Source } } | " +
            "ConvertTo-Json -Compress";

        try
        {
            var result = await ProcessRunner.RunAsync(
                "powershell",
                ["-NoProfile", "-NonInteractive", "-Command", script],
                ScanTimeout,
                cancellationToken);

            if (result.TimedOut || result.ExitCode != 0)
                return null;

            // A working module with nothing to report prints nothing at all; that is an empty result,
            // not a failure (treating it as one would add a roughly 16 second CLI pass to every clean scan
            // and log a misleading "module unavailable").
            if (string.IsNullOrWhiteSpace(result.StandardOutput))
                return [];

            // output that parsed to nothing is a genuinely broken response, so fall back
            var entries = WingetUpgradeParser.ParseModuleJson(result.StandardOutput);
            return entries.Count > 0 ? entries : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            _logging.Warn($"winget: PowerShell module path failed: {ex.Message}");
            return null;
        }
    }

    private async Task<IReadOnlyList<WingetUpgradeEntry>> ScanViaCliAsync(CancellationToken cancellationToken)
    {
        var entries = await RunUpgradeListAsync(
            ["upgrade", "--include-unknown", "--disable-interactivity", "--accept-source-agreements"],
            cancellationToken);

        // The Microsoft Store is a winget source of its own, and its packages are not all in the default
        // list: an app that was never matched to a winget manifest is only offered under `--source msstore`.
        // Asked separately and merged by id, so a package that IS in both appears once.
        var known = new HashSet<string>(entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        var store = await StoreUpgradesAsync(cancellationToken);
        var merged = entries.Concat(store.Where(e => known.Add(e.Id))).ToList();

        return merged;
    }

    /// <summary>
    /// The Store list is a bonus, never a reason to fail the scan: `--source msstore` prints "no installed
    /// package found" as an ERROR exit when nothing matches, and an unconfigured or refused source must not
    /// take winget's own results down with it.
    /// </summary>
    private async Task<IReadOnlyList<WingetUpgradeEntry>> StoreUpgradesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await RunUpgradeListAsync(
                [
                    "upgrade", "--include-unknown", "--source", "msstore",
                    "--disable-interactivity", "--accept-source-agreements",
                ],
                cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException or System.ComponentModel.Win32Exception or IOException
            or InvalidOperationException)
        {
            // InvalidOperationException included on purpose: a refused or unconfigured msstore source now
            // fails its listing loudly, and that must still not take winget's own results down with it.
            _logging.Info($"winget: the Store source could not be listed ({ex.Message}); continuing without it.");
            return [];
        }
    }

    /// <summary>
    /// The only non-zero codes a LISTING may end with and still be believed:
    /// APPINSTALLER_CLI_ERROR_NO_APPLICATIONS_FOUND (nothing matched, what `--source msstore` prints when
    /// no Store app is installed) and APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE (nothing to upgrade).
    /// Both mean "the list is empty", a real answer. Every other code means winget produced no list at
    /// all, and parsing its empty output as "no upgrades available" would make a broken winget look like a
    /// machine that is fully up to date.
    /// </summary>
    private static bool IsEmptyListExitCode(int exitCode) =>
        unchecked((uint)exitCode) is 0x8A150014u or 0x8A15002Bu;

    private async Task<IReadOnlyList<WingetUpgradeEntry>> RunUpgradeListAsync(
        IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await RunQueryAsync(arguments, ScanTimeout, cancellationToken);

        // a timeout is a failed scan, not an empty one; "nothing found" would hide every winget update
        if (result.TimedOut)
            throw new TimeoutException($"winget: scan timed out after {ScanTimeout.TotalSeconds:0} seconds.");

        if (result.ExitCode != 0 && !IsEmptyListExitCode(result.ExitCode))
            throw new InvalidOperationException($"winget: the upgrade list failed (exit 0x{result.ExitCode:X8}).");

        var shortened = new List<WingetUpgradeEntry>();
        var entries = WingetUpgradeParser.ParseCliTable(
            result.StandardOutput,
            id => _logging.Warn($"winget: a row's Id was shortened to '{id}'; looking it up by name."),
            shortened.Add);
        if (shortened.Count == 0)
            return entries;

        var completed = entries.ToList();
        var known = new HashSet<string>(completed.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var row in shortened)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullId = await ResolveShortenedIdAsync(row, cancellationToken);
            if (fullId is null)
            {
                _unresolvedShortIds++;
                _logging.Warn($"winget: could not complete the shortened Id '{row.Id}'; the row is left out.");
            }
            else if (known.Add(fullId))
            {
                completed.Add(row with { Id = fullId });
            }
        }

        return completed;
    }

    /// <summary>
    /// A narrow console shortens the Id of a long row, and the name is the only other key the row has. Asking
    /// for that one package alone gives a table small enough that winget prints its Id whole. A name that
    /// was shortened itself, or that could be read as an option, is not asked for.
    /// </summary>
    private async Task<string?> ResolveShortenedIdAsync(WingetUpgradeEntry row, CancellationToken cancellationToken)
    {
        var name = row.Name;
        if (name.Length == 0 || name.Contains('…') || name[0] is '-' or '/' || name.Any(char.IsControl) || name.Contains('"'))
            return null;

        try
        {
            var result = await RunQueryAsync(
                ["list", "--name", name, "--exact", "--disable-interactivity", "--accept-source-agreements"],
                ShowTimeout,
                cancellationToken);

            if (result.TimedOut || result.ExitCode != 0)
                return null;

            // The name alone can belong to another package: the Id must continue what winget printed.
            var fullId = WingetUpgradeParser.ParseListIdForName(result.StandardOutput, name);
            var shownPart = row.Id[..row.Id.IndexOf('…')];
            return fullId is not null && shownPart.Length > 0 && fullId.StartsWith(shownPart, StringComparison.OrdinalIgnoreCase)
                ? fullId
                : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            _logging.Warn($"winget: could not look up '{name}': {ex.Message}");
            return null;
        }
    }

    /// <summary>winget reports an unknown installed version as the literal "Unknown"; show nothing instead.</summary>
    private static string? NormalizeVersion(string version) =>
        string.IsNullOrWhiteSpace(version) || version.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            ? null
            : version;
}
