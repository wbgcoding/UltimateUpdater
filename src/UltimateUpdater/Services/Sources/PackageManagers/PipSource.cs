using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using UltimateUpdater.Models;

namespace UltimateUpdater.Services.Sources.PackageManagers;

/// <summary>
/// pip, scanned through EVERY registered Python interpreter (see <see cref="PythonInterpreters"/>),
/// never through whichever one PATH happens to resolve to. A machine with two interpreters installed
/// side by side (a real case: 3.13 and 3.14, both per-user) would show only the first one's packages;
/// PATH resolution is not consulted anywhere in this class. A row's <c>Id</c> carries the
/// interpreter's own path once more than one interpreter exists (<c>"{package}#{python.exe path}"</c>),
/// so install/uninstall/re-check always hit the SAME interpreter the row was found on; a single-interpreter
/// machine keeps the plain package name it always had. The interpreter path and the plain package name
/// both also live in <see cref="UpdateItem.Meta"/> for callers that already have the item in hand.
/// </summary>
public sealed partial class PipSource(LoggingService logging, HttpClient httpClient) : CliUpdateSource(logging)
{
    public override string Id => "pip";

    public override UpdateCategory Category => UpdateCategory.DeveloperTools;

    protected override string Executable => "pip";

    /// <summary>
    /// `pip list --outdated` asks the index about every installed package and prints its JSON only at
    /// the very end: measured 107 s of complete silence for 274 packages on one interpreter, alone and
    /// on a fast line. Silence is therefore no sign of a hang here, so it gets the same generous limit
    /// as the whole call.
    /// </summary>
    internal static readonly TimeSpan OutdatedListLimit = TimeSpan.FromMinutes(6);

    protected override TimeSpan ScanTimeout => OutdatedListLimit;

    protected override TimeSpan ScanIdleTimeout => OutdatedListLimit;

    /// <summary>
    /// Python writes to a redirected stdout in the ANSI code page (cp1252 here), so the first package
    /// description with an emoji makes pip die with UnicodeEncodeError (exit 2). Measured with
    /// 'pip inspect', which prints every installed package's metadata; any pip output can carry such text.
    /// Every pip call gets UTF-8 instead, which is also what ProcessRunner decodes.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> Utf8Environment = new Dictionary<string, string>
    {
        ["PYTHONIOENCODING"] = "utf-8",
        ["PYTHONUTF8"] = "1",
    };

    /// <summary>Shared by every PyPI-backed source (pip, uv-tool, pipx) so the base URL is written once.</summary>
    internal const string PyPiBaseUrl = "https://pypi.org/pypi/";

    /// <summary>
    /// The newest version PyPI lists for a package, for sources that only know what is installed (pipx,
    /// uv tool), together with how the lookup ended so the caller can tell "PyPI does not know it" from
    /// "PyPI could not be asked". The outcome is null when no lookup was made (an id that is not a safe
    /// argument). No answer means no known newer version, never an assumed one.
    /// </summary>
    internal static async Task<(string? Latest, RegistryFetch? Fetch)> LatestOnPyPiAsync(
        HttpClient httpClient, LoggingService logging, string sourceId, string packageId, CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsSafePositionalArgument(packageId))
            return (null, null);

        var url = $"{PyPiBaseUrl}{Uri.EscapeDataString(packageId)}/json";
        var fetch = await RegistryEnrichment.FetchRawOutcomeAsync(httpClient, url, logging, sourceId, packageId, cancellationToken);

        return (fetch.Body is null ? null : PackageMetadataParsers.ParsePyPiLatest(fetch.Body).AvailableVersion, fetch);
    }

    private PipBlockedStore? _blockedStore;

    /// <summary>One store per source, created on first use so the data folder is not touched before it is
    /// needed; a test hands in a store on a temporary file instead. The elevated worker gets a store without
    /// a path: resolving <see cref="PipBlockedStore.DefaultPath"/> would run AppPaths as admin.</summary>
    internal PipBlockedStore BlockedStore
    {
        get => LazyInitializer.EnsureInitialized(ref _blockedStore, () => RunsInElevatedWorker
            ? new PipBlockedStore(string.Empty, Logging, writable: false)
            : new PipBlockedStore(PipBlockedStore.DefaultPath, Logging))!;
        init => _blockedStore = value;
    }

    /// <summary>Test seam for <see cref="ElevationService.IsElevatedWorkerProcess"/>, which is fixed per process.</summary>
    internal bool RunsInElevatedWorker { get; init; } = ElevationService.IsElevatedWorkerProcess;

    private const string PackageMetaKey = "pipPackage";
    private const string InterpreterMetaKey = "pythonPath";
    private const int MaxParallelInterpreters = 3;

    /// <summary>Test seam: the real implementation reads the actual registry, a test hands back a
    /// fabricated interpreter set instead.</summary>
    internal Func<IReadOnlyList<PythonInterpreter>> DiscoverInterpreters { get; init; } =
        () => PythonInterpreters.Discover(WindowsRegistryView.Instance);

    /// <summary>At least one interpreter is registered. Registry-only, like the scan itself: PATH is never
    /// consulted here either. Whether an interpreter actually has pip is decided per interpreter during the
    /// scan, where a missing pip counts as an absent tool and not as a failure.</summary>
    public override Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(DiscoverInterpreters().Count > 0);

    /// <summary>
    /// pip's outdated listing carries neither a date, a size nor a publisher, so all three are read
    /// afterwards from the public PyPI JSON API for the exact version being offered; read-only, no key.
    /// A package PyPI has nothing to say about the publisher for (unlisted, a private index, or simply no
    /// author/maintainer declared) falls back to the installed copy's own METADATA file
    /// (<see cref="PipDistInfoMetadata"/>), read straight off disk, no second network request for the one
    /// fact the JSON fetch above did not already carry.
    /// </summary>
    public override async Task<UpdateEnrichment?> EnrichAsync(UpdateItem item, CancellationToken cancellationToken)
    {
        var packageName = PackageName(item);
        if (string.IsNullOrWhiteSpace(item.AvailableVersion) || !ProcessRunner.IsSafePositionalArgument(packageName))
            return null;

        var url = $"{PyPiBaseUrl}{Uri.EscapeDataString(packageName)}/{Uri.EscapeDataString(item.AvailableVersion)}/json";
        var enrichment = await RegistryEnrichment.FetchAsync(
            httpClient, url, PackageMetadataParsers.ParsePyPiRelease, Logging, Id, packageName, cancellationToken);

        if (enrichment is { Publisher: not null })
            return enrichment;

        if (PipDistInfoMetadata.ReadPublisher(PythonInterpreters.SitePackagesForExe(InterpreterPath(item)), packageName) is not { } localPublisher)
            return enrichment;

        return (enrichment ?? default) with { Publisher = localPublisher };
    }

    /// <summary>One entry per interpreter that has already logged its own missing/unavailable
    /// 'pip inspect', so a repeated scan on that same interpreter does not repeat the log line.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _loggedMissingInspect =
        new(StringComparer.OrdinalIgnoreCase);

    protected override async Task<IReadOnlyList<UpdateItem>> ScanCoreAsync(CancellationToken cancellationToken)
    {
        var interpreters = DiscoverInterpreters();
        if (interpreters.Count == 0)
            return [];

        var multiple = interpreters.Count > 1;
        // Each interpreter is a long pip process with its own output buffer; a machine with many Pythons
        // would otherwise start them all at once.
        var perInterpreter = await BoundedFanOut.SelectAsync(
            interpreters,
            (interpreter, token) => ScanInterpreterAsync(interpreter, multiple, token),
            cancellationToken,
            limit: MaxParallelInterpreters);

        return CombineInterpreterResults(perInterpreter);
    }

    /// <summary>
    /// One interpreter failing keeps every other interpreter's rows (it is logged where it happened). When
    /// EVERY interpreter failed there is no answer at all, which must surface as a failed source and not as
    /// a machine with nothing to update: the first failure is rethrown unchanged.
    /// </summary>
    internal static IReadOnlyList<UpdateItem> CombineInterpreterResults(
        IReadOnlyList<(IReadOnlyList<UpdateItem>? Rows, Exception? Error)> results)
    {
        if (results.Count > 0 && results.All(r => r.Error is not null))
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(results[0].Error!).Throw();

        return results.SelectMany(r => r.Rows ?? []).ToList();
    }

    /// <summary>
    /// One interpreter's own scan, isolated from every other one: an interpreter whose pip is broken, too
    /// old, or simply refuses to run must not blank out every OTHER interpreter's perfectly good results,
    /// the same "one failure never kills the rest" rule <see cref="ScanOrchestrator"/> already applies
    /// across whole sources, extended here across the interpreters one source now covers.
    /// </summary>
    private async Task<(IReadOnlyList<UpdateItem>? Rows, Exception? Error)> ScanInterpreterAsync(
        PythonInterpreter interpreter, bool multiple, CancellationToken cancellationToken)
    {
        ProcessResult result;
        try
        {
            var run = await ProcessRunner.RunAsync(
                interpreter.PythonExe,
                ["-m", "pip", "list", "--outdated", "--format=json", "--disable-pip-version-check"],
                ScanTimeout, cancellationToken, Utf8Environment, ScanIdleTimeout);

            if (IsPipNotInstalled(interpreter, run, PipFoldersPresent))
            {
                Logging.Info($"pip ({interpreter.DisplayLabel}): pip is not installed for this interpreter; nothing to scan.");
                return ([], null);
            }

            result = EnsureScanCompleted(run);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ExternalToolCrashedException
                                       or ProcessIdleTimeoutException or System.ComponentModel.Win32Exception)
        {
            Logging.Warn($"pip ({interpreter.DisplayLabel}): scan failed; {ex.Message}");
            return (null, ex);
        }

        var (listed, blocked) = BlockedStore.Apply(
            interpreter.PythonExe, PackageManagerParsers.ParsePipJson(result.StandardOutput).ToList());
        foreach (var package in blocked)
            Logging.Info($"pip ({interpreter.DisplayLabel}): not offering {package.Id} {package.Available}; installing it failed here before and pip offers nothing newer.");

        var outdated = listed.ToList();
        var heldBackIds = await FindHeldBackIdsAsync(interpreter, outdated, cancellationToken);

        return (outdated
            .Where(p => !heldBackIds.Contains(p.Id))
            .Select(p => CreateItem(p, interpreter, multiple))
            .ToList(), null);
    }

    /// <summary>
    /// Every package of every interpreter, like the scan's own rows. Whether another package needs one comes from
    /// `pip list --not-required`: a package it prints has no dependent, one it leaves out is required. When that second
    /// call fails the flag stays unknown instead of guessing. An interpreter without pip has nothing to list; when every
    /// interpreter fails the first failure is rethrown, so a broken pip never reads as an empty machine.
    /// </summary>
    public override async Task<IReadOnlyList<UpdateItem>> ListInstalledAsync(CancellationToken cancellationToken)
    {
        var interpreters = DiscoverInterpreters();
        if (interpreters.Count == 0)
            return [];

        var multiple = interpreters.Count > 1;
        var perInterpreter = await BoundedFanOut.SelectAsync(
            interpreters,
            (interpreter, token) => ListInterpreterAsync(interpreter, multiple, token),
            cancellationToken,
            limit: MaxParallelInterpreters);

        return CombineInterpreterResults(perInterpreter);
    }

    private async Task<(IReadOnlyList<UpdateItem>? Rows, Exception? Error)> ListInterpreterAsync(
        PythonInterpreter interpreter, bool multiple, CancellationToken cancellationToken)
    {
        try
        {
            var run = await ProcessRunner.RunAsync(
                interpreter.PythonExe, ["-m", "pip", "list", "--format=json", "--disable-pip-version-check"],
                ScanTimeout, cancellationToken, Utf8Environment, ScanIdleTimeout);

            if (IsPipNotInstalled(interpreter, run, PipFoldersPresent))
                return ([], null);

            EnsureListCompleted(run);
            var all = InstalledListParsers.ParsePipList(run.StandardOutput);
            var free = await ReadNotRequiredAsync(interpreter, all.Count, cancellationToken);

            return (InstalledListParsers.MarkPipRequired(all, free)
                .Select(p => CreateItem(new OutdatedPackage(p.Id, p.Name, p.Version, null), interpreter, multiple, p.RequiredByOthers))
                .ToList(), null);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ExternalToolCrashedException
                                       or ProcessIdleTimeoutException or System.ComponentModel.Win32Exception)
        {
            Logging.Warn($"pip ({interpreter.DisplayLabel}): listing failed; {ex.Message}");
            return (null, ex);
        }
    }

    /// <summary>The packages nothing else needs, or null when the call did not give a usable answer (a dependency tree
    /// always has a leaf, so an empty answer for a non-empty install is no answer).</summary>
    private async Task<IReadOnlyList<InstalledPackage>?> ReadNotRequiredAsync(
        PythonInterpreter interpreter, int installedCount, CancellationToken cancellationToken)
    {
        try
        {
            var run = await ProcessRunner.RunAsync(
                interpreter.PythonExe, ["-m", "pip", "list", "--not-required", "--format=json", "--disable-pip-version-check"],
                ScanTimeout, cancellationToken, Utf8Environment, ScanIdleTimeout);

            if (run.TimedOut || run.ExitCode != 0)
                return null;

            var free = InstalledListParsers.ParsePipList(run.StandardOutput);
            return free.Count == 0 && installedCount > 0 ? null : free;
        }
        catch (Exception ex) when (ex is ProcessIdleTimeoutException or System.ComponentModel.Win32Exception)
        {
            Logging.Warn($"pip ({interpreter.DisplayLabel}): could not tell which packages others need; {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// A Python installed without pip (installer box unticked, an embeddable or vendor-registered build)
    /// answers <c>-m pip</c> with "No module named pip". That is a tool that is not there, not a source that
    /// failed. A pip that IS on disk but fails to import stays an error: the repair path in InstallAsync
    /// handles that case, and hiding it would leave a broken pip unnoticed. The probe receives the
    /// interpreter's site-packages folder and says whether pip's folder or dist-info is in it.
    /// </summary>
    internal static bool IsPipNotInstalled(
        PythonInterpreter interpreter, ProcessResult result, Func<string?, bool> pipOnDisk)
    {
        if (result.TimedOut || result.ExitCode == 0)
            return false;

        var output = result.StandardError + " " + result.StandardOutput;
        return NoPipModule.IsMatch(output)
            && !pipOnDisk(PythonInterpreters.SitePackagesFor(interpreter));
    }

    private static readonly System.Text.RegularExpressions.Regex NoPipModule = new(
        @"No module named '?pip\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool PipFoldersPresent(string? sitePackages)
    {
        if (string.IsNullOrEmpty(sitePackages) || !Directory.Exists(sitePackages))
            return false;

        try
        {
            return Directory.Exists(Path.Combine(sitePackages, "pip"))
                || Directory.EnumerateDirectories(sitePackages, "pip-*.dist-info").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable folder: assume pip is there so the real error stays visible.
            return true;
        }
    }

    private UpdateItem CreateItem(OutdatedPackage package, PythonInterpreter interpreter, bool multiple, bool? requiredByOthers = null)
    {
        var id = BuildId(package.Id, interpreter, multiple);
        var name = multiple ? $"{package.Name} ({interpreter.DisplayLabel})" : package.Name;

        return new UpdateItem
        {
            Id = id,
            SourceId = Id,
            Category = Category,
            Name = name,
            InstalledVersion = package.Installed,
            AvailableVersion = package.Available,
            IsCritical = SecurityRelevance.IsSecurityRelevant(package.Id, package.Name),
            RequiredByOthers = requiredByOthers,
            Meta = new Dictionary<string, string>
            {
                [PackageMetaKey] = package.Id,
                [InterpreterMetaKey] = interpreter.PythonExe,
            },
        };
    }

    /// <summary>
    /// The row Id: the plain package name while only one interpreter exists at all (so a single-interpreter
    /// machine's rows look exactly like they always did), or "package#python.exe path" once a second
    /// interpreter is in the picture and a bare package name cannot tell two rows apart.
    /// <see cref="ParseId"/> is this function's own inverse.
    /// </summary>
    internal static string BuildId(string packageId, PythonInterpreter interpreter, bool multiple) =>
        multiple ? $"{packageId}#{interpreter.PythonExe}" : packageId;

    /// <summary>The real pip package name, whether the row's Id is the plain name (one interpreter) or a
    /// composite one (more than one): the Meta value is authoritative when present, falling back to Id
    /// for anything that predates this field or was built without it.</summary>
    internal static string PackageName(UpdateItem item) =>
        item.Meta.TryGetValue(PackageMetaKey, out var name) ? name : item.Id;

    /// <summary>The interpreter this row was found on. Falls back to <see cref="OwnPython"/> only for an
    /// item that somehow carries no interpreter metadata at all, which normal scanning never produces.</summary>
    internal static string InterpreterPath(UpdateItem item) =>
        item.Meta.TryGetValue(InterpreterMetaKey, out var path) ? path : OwnPython();

    /// <summary>The interpreter a pip install runs against, for deciding which installs may overlap: the
    /// Meta value when present, else the one in a composite Id, else empty. Pure; never probes the machine.</summary>
    internal static string LaneInterpreter(string itemId, IReadOnlyDictionary<string, string>? meta) =>
        meta is not null && meta.TryGetValue(InterpreterMetaKey, out var path) && !string.IsNullOrEmpty(path)
            ? path
            : ParseId(itemId).InterpreterPath ?? string.Empty;

    /// <summary>
    /// Parses a row Id back into its package name and (when the Id is the composite, multi-interpreter
    /// form) interpreter path. Kept for callers that only have the Id string; <see cref="GetInstalledVersionAsync"/>
    /// does not need it, since it receives the full item and reads Meta directly (a plain
    /// single-interpreter Id never carries the interpreter path).
    /// </summary>
    internal static (string PackageName, string? InterpreterPath) ParseId(string id)
    {
        var separator = id.IndexOf('#');
        return separator < 0 ? (id, null) : (id[..separator], id[(separator + 1)..]);
    }

    /// <summary>
    /// A dependent's own pin can forbid the exact upgrade pip's outdated list just offered (an
    /// installed package's own metadata says so; see <see cref="PipDependencyGuard"/>), which showed up
    /// as the same handful of packages coming back update after update: pip flips one up, the OTHER
    /// package's next scan flips it right back down, forever. Read-only, best-effort: a failure here
    /// (older pip, unexpected output) leaves the outdated list exactly as pip reported it rather than
    /// losing the scan over an enhancement.
    /// </summary>
    private async Task<IReadOnlySet<string>> FindHeldBackIdsAsync(
        PythonInterpreter interpreter, IReadOnlyList<OutdatedPackage> outdated, CancellationToken cancellationToken)
    {
        if (outdated.Count == 0)
            return new HashSet<string>(StringComparer.Ordinal);

        ProcessResult inspectResult;
        try
        {
            inspectResult = await ProcessRunner.RunAsync(
                interpreter.PythonExe, ["-m", "pip", "inspect", "--disable-pip-version-check"],
                ScanTimeout, cancellationToken, Utf8Environment, ScanIdleTimeout);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logging.Warn($"pip ({interpreter.DisplayLabel}): could not run 'pip inspect' to check for held-back packages: {ex.Message}");
            return new HashSet<string>(StringComparer.Ordinal);
        }

        if (inspectResult.TimedOut || inspectResult.ExitCode != 0)
        {
            if (_loggedMissingInspect.TryAdd(interpreter.PythonExe, 0))
                Logging.Info(inspectResult.TimedOut
                    ? $"pip ({interpreter.DisplayLabel}): 'pip inspect' timed out; skipping the held-back-package check."
                    : $"pip ({interpreter.DisplayLabel}): 'pip inspect' failed ({ToolOutput.Summarize(null, inspectResult.StandardError, inspectResult.ExitCode, maxChars: 300)}); skipping the held-back-package check.");

            return new HashSet<string>(StringComparer.Ordinal);
        }

        var report = PipDependencyGuard.Parse(inspectResult.StandardOutput);
        if (report is null)
        {
            if (_loggedMissingInspect.TryAdd(interpreter.PythonExe, 0))
                Logging.Info($"pip ({interpreter.DisplayLabel}): 'pip inspect' did not return the expected JSON; skipping the held-back-package check.");

            return new HashSet<string>(StringComparer.Ordinal);
        }

        var candidates = outdated
            .Where(p => !string.IsNullOrEmpty(p.Available))
            .Select(p => new PipDependencyGuard.Candidate(p.Id, p.Available!))
            .ToList();

        var heldBack = PipDependencyGuard.FindHeldBack(candidates, report);
        foreach (var entry in heldBack)
            Logging.Info(entry.LogLine);

        return heldBack.Select(h => h.Id).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Every install runs through the interpreter itself (<c>python.exe -m pip</c>), never pip's own
    /// launcher file directly: the launcher stays locked while it runs, and pip upgrading ITSELF
    /// ("pip install --upgrade pip") would then try to replace the very file it is currently executing
    /// from. python.exe is not the file being replaced, so nothing is locked against itself, and pip's own
    /// documentation gives this as the safe form on Windows for exactly this reason.
    /// </summary>
    protected override string ExecutableFor(UpdateItem item) => InterpreterPath(item);

    /// <summary>
    /// The python.exe belonging to the SAME installation as whichever pip was resolved via PATH: used
    /// only as a last-resort fallback for an item that somehow carries no interpreter metadata at all.
    /// Derived from where a PATH pip resolves to; python.exe sits either right next to it (a venv's
    /// Scripts/bin) or one directory up (pip.exe in ...\Scripts, python.exe in the installation root).
    /// Falls back to the bare "python" name only when neither can be found.
    /// </summary>
    internal static string OwnPython()
    {
        if (ProcessRunner.Resolve("pip") is { } pipPath
            && Path.GetDirectoryName(pipPath) is { } pipDirectory)
        {
            var sibling = Path.Combine(pipDirectory, "python.exe");
            if (File.Exists(sibling))
                return sibling;

            if (Path.GetDirectoryName(pipDirectory) is { } installRoot)
            {
                var oneUp = Path.Combine(installRoot, "python.exe");
                if (File.Exists(oneUp))
                    return oneUp;
            }
        }

        return "python";
    }

    /// <summary>The re-check runs against the SAME interpreter the row was found on, read from the item's
    /// own metadata rather than parsed out of its Id: on a single-interpreter machine the Id is a plain
    /// package name with no "#" (see the class comment), so parsing the Id alone can never recover the
    /// interpreter path there, even though it is right there in Meta. This override entirely replaces
    /// the base's single-executable implementation, which has no way to know which of several
    /// interpreters a bare package name refers to.</summary>
    public override async Task<string?> GetInstalledVersionAsync(UpdateItem item, CancellationToken cancellationToken)
    {
        var packageName = PackageName(item);
        if (!ProcessRunner.IsSafePositionalArgument(packageName))
            return null;

        var python = InterpreterPath(item);

        try
        {
            var result = await ProcessRunner.RunAsync(
                python, ["-m", "pip", "show", packageName, "--disable-pip-version-check"], ScanTimeout, cancellationToken, Utf8Environment);
            return result.TimedOut || result.ExitCode != 0
                ? null
                : PackageManagerParsers.ParsePipShowVersion(result.StandardOutput);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Logging.Warn($"pip: could not re-check the installed version of '{packageName}': {ex.Message}");
            return null;
        }
    }

}
