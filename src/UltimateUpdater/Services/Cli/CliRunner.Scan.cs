using System.Collections.Concurrent;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cli;

// --list: updates, installed programs and cleanup profiles, as text or as JSON.
internal sealed partial class CliRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>One scanned update with the marks the window shows. The key is <c>source:id</c>, the only thing a command line names a row by.</summary>
    internal sealed record CliRow(
        UpdateItem Item, string Key, bool NeedsAdmin, bool Major, bool HeldBack, bool Ignored, bool Snoozed, bool OwnApp)
    {
        public bool Critical => Item.IsCritical;

        /// <summary>A launcher or Store row: it can only be opened in its own app, never installed from here.</summary>
        public bool OpenYourself => !Item.CanInstall && !string.IsNullOrWhiteSpace(Item.OpenTarget);

        /// <summary>This app's own row installs through its signed self-update in the window, never from a command line run that is itself this exe.</summary>
        public bool Installable => Item.CanInstall && !OwnApp;

        public bool Hidden => Ignored || Snoozed;
    }

    /// <summary>The result of one fresh scan: every row found, and how many of the sources that ran failed.</summary>
    internal sealed record CliScan(IReadOnlyList<CliRow> Rows, int SourcesFailed, int SourcesRan, IReadOnlySet<string>? FailedSources = null)
    {
        /// <summary>True when the named source ran into an error: a row of it that is missing may only be missing because of that.</summary>
        public bool SourceFailed(string sourceId) => FailedSources?.Contains(sourceId) == true;

        /// <summary>At least one source ran and none of them delivered.</summary>
        public bool AllFailed => SourcesFailed > 0 && SourcesFailed == SourcesRan;
    }

    private CliServices Deps => services ?? throw new InvalidOperationException("The command line runner has no services.");

    private static T Need<T>(T? part, string name)
        where T : class =>
        part ?? throw new InvalidOperationException($"The command line runner has no {name}.");

    private async Task<int> ListAsync(CliCommand command, CancellationToken cancellationToken) => command.ListTarget switch
    {
        CliListTarget.Updates => await ListUpdatesAsync(command.Json, cancellationToken),
        CliListTarget.Programs => await ListProgramsAsync(command.Json, cancellationToken),
        CliListTarget.Profiles => ListProfiles(command.Json),
        _ => Usage("unknown list kind"),
    };

    /// <summary>
    /// Scans with the window's own orchestrator, so the same sources, the same enabled switches and the same limits apply.
    /// A failed source goes to standard error as one line; it never stops the others.
    /// </summary>
    internal async Task<CliScan> ScanAsync(CancellationToken cancellationToken)
    {
        var scan = Need(Deps.Scan, "scan");
        var found = new ConcurrentQueue<UpdateItem>();
        var states = new ConcurrentDictionary<string, (ProviderScanState State, string? Reason)>(StringComparer.Ordinal);

        void OnItem(UpdateItem item) => found.Enqueue(item);
        void OnStatus(ProviderStatus status) => states[status.SourceId] = (status.State, status.Detail ?? status.ErrorMessage);

        scan.ItemFound += OnItem;
        scan.ProviderStatusChanged += OnStatus;
        try
        {
            await scan.RunAsync(cancellationToken);
        }
        finally
        {
            scan.ItemFound -= OnItem;
            scan.ProviderStatusChanged -= OnStatus;
        }

        // The orchestrator ends a cancelled scan quietly with what it had; a stopped run must not print that as a result.
        cancellationToken.ThrowIfCancellationRequested();

        var failed = 0;
        var ran = 0;
        var failedSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (sourceId, (state, reason)) in states.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (state == ProviderScanState.Error)
            {
                failed++;
                failedSources.Add(sourceId);
                ran++;
                var text = CliText.Field(reason);
                output.WriteErrorLine($"source {CliText.Field(SourceNames.Display(sourceId))} failed: {(text.Length == 0 ? "unknown error" : text)}");
            }
            else if (state == ProviderScanState.Done)
            {
                ran++;
            }
        }

        if (scan.WasOffline)
            output.WriteErrorLine("no internet connection: the sources that need it were skipped");

        return new CliScan(BuildRows(found), failed, ran, failedSources);
    }

    /// <summary>Turns the found items into marked rows, once per key, in a stable order (name, then key).</summary>
    private List<CliRow> BuildRows(IEnumerable<UpdateItem> items)
    {
        var settings = Deps.Settings.Current;
        var now = Deps.Time.GetUtcNow();
        var rows = new Dictionary<string, CliRow>(StringComparer.Ordinal);

        foreach (var item in items)
        {
            var key = $"{item.SourceId}:{item.Id}";
            if (rows.ContainsKey(key))
                continue;

            var versionKey = string.IsNullOrEmpty(item.AvailableVersion) ? null : $"{key}@{item.AvailableVersion}";
            var ignored = settings.Excludes.Contains(key) || (versionKey is not null && settings.Excludes.Contains(versionKey));
            var snoozed = IsSnoozed(settings.Snoozed, key, now) || (versionKey is not null && IsSnoozed(settings.Snoozed, versionKey, now));

            rows[key] = new CliRow(
                item,
                key,
                NeedsAdmin: InstallQueue.ItemNeedsElevation(item, InstallAction.Install),
                Major: VersionJump.IsMajorJump(item.InstalledVersion, item.AvailableVersion),
                HeldBack: HoldBack.IsHeldBack(item.PublishDate, settings.Install.HoldBackDays, now),
                Ignored: ignored,
                Snoozed: snoozed,
                OwnApp: AutoUpdateSelector.IsOwnApp(item.Id, item.Name));
        }

        return [.. rows.Values.OrderBy(r => r.Item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Key, StringComparer.Ordinal)];
    }

    private static bool IsSnoozed(IReadOnlyDictionary<string, DateTimeOffset> snoozed, string key, DateTimeOffset now) =>
        snoozed.TryGetValue(key, out var until) && until > now;

    private async Task<int> ListUpdatesAsync(bool json, CancellationToken cancellationToken)
    {
        var scan = await ScanAsync(cancellationToken);
        var rows = scan.Rows.Where(r => !r.Hidden).ToList();

        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(
                rows.Select(r => new
                {
                    key = r.Key,
                    source = r.Item.SourceId,
                    id = r.Item.Id,
                    name = r.Item.Name,
                    installed = r.Item.InstalledVersion,
                    available = r.Item.AvailableVersion,
                    needsAdmin = r.NeedsAdmin,
                    critical = r.Critical,
                    major = r.Major,
                    heldBack = r.HeldBack,
                    installable = r.Installable,
                }),
                JsonOptions));
        }
        else
        {
            foreach (var row in rows)
                output.WriteLine(Line(row));

            output.WriteLine($"{rows.Count} updates, {rows.Count(r => r.NeedsAdmin)} need admin rights");
        }

        return scan.AllFailed ? ExitFailed : ExitDone;
    }

    /// <summary>One text line: key, name, versions, then the marks in brackets, columns two spaces apart.</summary>
    private static string Line(CliRow row)
    {
        var columns = new List<string>
        {
            CliText.Field(row.Key),
            CliText.Field(row.Item.Name),
            $"{VersionText(row.Item.InstalledVersion)} -> {VersionText(row.Item.AvailableVersion)}",
        };

        var marks = new List<string>();
        if (row.NeedsAdmin)
            marks.Add("[admin]");
        if (row.Critical)
            marks.Add("[critical]");
        if (row.Major)
            marks.Add("[major]");
        if (row.HeldBack)
            marks.Add("[held back]");
        if (row.OpenYourself)
            marks.Add("[open yourself]");

        if (marks.Count > 0)
            columns.Add(string.Join(' ', marks));

        return string.Join("  ", columns);
    }

    private static string VersionText(string? version) => string.IsNullOrWhiteSpace(version) ? "?" : CliText.Field(version);

    private async Task<int> ListProgramsAsync(bool json, CancellationToken cancellationToken)
    {
        var read = Need(Deps.ReadPrograms, "program reader");
        var programs = (await read(cancellationToken))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .ToList();

        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(
                programs.Select(p => new
                {
                    name = p.Name,
                    version = p.Version,
                    publisher = p.Publisher,
                    kind = p.Kind.ToString(),
                    sizeBytes = p.SizeBytes,
                }),
                JsonOptions));
        }
        else
        {
            foreach (var p in programs)
                output.WriteLine($"{CliText.Field(p.Name)}  {CliText.Field(p.Version)}  {CliText.Field(p.Publisher)}  {p.Kind}");
        }

        return ExitDone;
    }

    private int ListProfiles(bool json)
    {
        var profiles = Need(Deps.Profiles, "profile store").All();

        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(
                profiles.Select(p => new { id = p.Id, name = p.Name, builtIn = CleanupProfileIds.IsBuiltIn(p.Id) }),
                JsonOptions));
        }
        else
        {
            foreach (var p in profiles)
                output.WriteLine($"{CliText.Field(p.Id)}  {CliText.Field(p.Name)}");
        }

        return ExitDone;
    }
}
