using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Install;
using UltimateUpdater.Services.Processes;
using UltimateUpdater.Services.Scan;
using UltimateUpdater.Services.SelfUpdate;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Services.App;

/// <summary>One file of the diagnostics package: its name inside the zip and its exact text.</summary>
public sealed record DiagnosticsPart(string FileName, string Content);

/// <summary>What the scan found for one source, as the diagnostics package states it. <see cref="Duration"/> stays null until a scan measures it.</summary>
public sealed record DiagnosticsSourceInfo(
    string Id, bool Enabled, ProviderScanState? State, int Rows, TimeSpan? Duration, string? Failure);

/// <summary>Everything the four parts are built from, already read from the app. No WPF, no file access: tests hand a seeded instance in.</summary>
public sealed record DiagnosticsInput(
    string AppVersion,
    bool Portable,
    string DataFolderKind,
    string WindowsVersion,
    string Architecture,
    string Runtime,
    string UiLanguage,
    string Theme,
    IReadOnlyList<DiagnosticsSourceInfo> Sources,
    AppSettings Settings,
    IReadOnlyList<string> LogLines);

/// <summary>
/// The diagnostics package behind "Save diagnostics": exactly four parts (system, sources, settings, log), each a plain
/// text file the user sees in full before anything is written. Made only on a click, saved only where the user picks,
/// never sent by the app. Every string that can carry a path goes through <see cref="LoggingService.Redact"/> (and the
/// user name as a path segment) a second time here, so the file holds no user path whatever a setting or a log line
/// carried. The zip is written from the SAME part list the preview shows, so the two cannot differ.
/// </summary>
public static class DiagnosticsBundle
{
    public const string SystemFileName = "system.txt";
    public const string SourcesFileName = "sources.txt";
    public const string SettingsFileName = "settings.json";
    public const string LogFileName = "log.txt";

    internal const int MaxLogLines = 3000;

    /// <summary>Today and yesterday.</summary>
    private const int LogDays = 2;

    private const int MaxFailureChars = 400;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static SettingsService? _settings;
    private static LoggingService? _logging;

    /// <summary>The scan's live statuses; set by the main view model, which owns them. Null before the main window exists.</summary>
    internal static Func<IReadOnlyList<ProviderStatus>>? ScanStatuses { get; set; }

    /// <summary>Wired once at startup so the package can read the settings and the log of this run.</summary>
    internal static void Configure(SettingsService settings, LoggingService logging)
    {
        _settings = settings;
        _logging = logging;
    }

    /// <summary>The four parts, in the order the preview shows them.</summary>
    public static IReadOnlyList<DiagnosticsPart> Collect(DiagnosticsInput input) =>
    [
        new(SystemFileName, BuildSystem(input)),
        new(SourcesFileName, BuildSources(input)),
        new(SettingsFileName, BuildSettings(input.Settings)),
        new(LogFileName, BuildLog(input.LogLines)),
    ];

    /// <summary>Reads the live state of the app and builds the four parts. Reads the log files, so call it off the UI thread.</summary>
    public static IReadOnlyList<DiagnosticsPart> CollectLive() => Collect(ReadLive());

    /// <summary>Writes exactly <paramref name="parts"/> into one zip at <paramref name="path"/>: a temp file first, then moved over, so a failed write never leaves half a package under the chosen name.</summary>
    public static void WriteZip(IReadOnlyList<DiagnosticsPart> parts, string path)
    {
        var temp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var part in parts)
                {
                    var entry = zip.CreateEntry(part.FileName, CompressionLevel.Optimal);
                    using var writer = entry.Open();
                    var bytes = Utf8NoBom.GetBytes(part.Content);
                    writer.Write(bytes, 0, bytes.Length);
                }
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    internal static DiagnosticsInput ReadLive()
    {
        var settings = _settings?.Current ?? new AppSettings();
        var logLines = _logging?.ReadRecentLines(MaxLogLines, LogDays) ?? [];
        var statuses = ScanStatuses?.Invoke() ?? [];

        var sources = SourceRegistry.KnownIds
            .Select(id =>
            {
                var status = statuses.FirstOrDefault(s => s.SourceId == id);
                var failure = status is { State: ProviderScanState.Error } ? status.Detail ?? status.ErrorMessage : null;
                return new DiagnosticsSourceInfo(
                    id, settings.Sources.GetValueOrDefault(id, true), status?.State, status?.FoundCount ?? 0, Duration: null, failure);
            })
            .ToList();

        return new DiagnosticsInput(
            SelfUpdateService.CurrentVersion,
            AppPaths.IsPortable,
            DataFolderKind(),
            ErrorReportBuilder.WindowsVersionText(),
            RuntimeInformation.OSArchitecture.ToString(),
            RuntimeInformation.FrameworkDescription,
            LocalizationService.Instance.CurrentLanguage,
            settings.Ui.Theme,
            sources,
            settings,
            logLines);
    }

    /// <summary>"portable", "default" (the roaming folder) or "moved" (a folder the user chose): never the path itself.</summary>
    private static string DataFolderKind()
    {
        if (AppPaths.IsPortable)
            return "portable";

        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UltimateUpdater");
        return string.Equals(
            AppDataTrim(AppPaths.DataDirectory), AppDataTrim(standard), StringComparison.OrdinalIgnoreCase)
            ? "default"
            : "moved";

        static string AppDataTrim(string path) => path.TrimEnd('\\', '/');
    }

    private static string BuildSystem(DiagnosticsInput input)
    {
        var enabled = input.Sources.Count(source => source.Enabled);
        var lines = new[]
        {
            $"App version: {input.AppVersion}",
            $"Install kind: {(input.Portable ? "portable" : "installed")}",
            $"Data folder: {input.DataFolderKind}",
            $"Windows: {input.WindowsVersion}",
            $"Architecture: {input.Architecture}",
            $".NET runtime: {input.Runtime}",
            $"Language: {input.UiLanguage}",
            $"Theme: {input.Theme}",
            string.Create(CultureInfo.InvariantCulture, $"Enabled sources: {enabled} of {input.Sources.Count}"),
        };
        return Scrub(string.Join(Environment.NewLine, lines)) + Environment.NewLine;
    }

    private static string BuildSources(DiagnosticsInput input)
    {
        var lines = new List<string>();
        foreach (var source in input.Sources)
        {
            var result = source.State switch
            {
                ProviderScanState.Done => "ok",
                ProviderScanState.Error => "failed",
                ProviderScanState.NotInstalled => "absent",
                ProviderScanState.Cancelled => "cancelled",
                ProviderScanState.Scanning => "running",
                _ => "not scanned",
            };

            var line = string.Create(CultureInfo.InvariantCulture,
                $"{source.Id}: {(source.Enabled ? "enabled" : "disabled")}, last scan {result}, {source.Rows} rows");
            if (source.Duration is { } duration)
                line += string.Create(CultureInfo.InvariantCulture, $", {duration.TotalSeconds:0.#} s");

            lines.Add(line);
            if (source.State == ProviderScanState.Error && !string.IsNullOrWhiteSpace(source.Failure))
                lines.Add("    " + CondenseFailure(source.Failure));
        }

        return Scrub(string.Join(Environment.NewLine, lines)) + Environment.NewLine;
    }

    /// <summary>The failure text the way a failed row's details are condensed, on one line.</summary>
    private static string CondenseFailure(string text)
    {
        string condensed;
        if (InstallErrorExplainer.TryExtractCode(text) is { } code)
        {
            condensed = ToolOutput.Summarize(text, null, code, MaxFailureChars);
        }
        else
        {
            condensed = string.Join(
                " · ",
                text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (condensed.Length > MaxFailureChars)
                condensed = condensed[..MaxFailureChars];
        }

        return condensed.Replace("\r", " ").Replace("\n", " ");
    }

    private static string BuildSettings(AppSettings settings)
    {
        var node = JsonSerializer.SerializeToNode(settings, SettingsJson);
        return JsonSerializer.Serialize(RedactNode(node), SettingsJson) + Environment.NewLine;
    }

    /// <summary>Every string value AND every property name goes through <see cref="Scrub"/>: a package key or a custom cleanup folder can carry a path.</summary>
    private static JsonNode? RedactNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (name, value) in obj.ToList())
                    copy[Scrub(name)] = RedactNode(value);
                return copy;
            case JsonArray array:
                var items = new JsonArray();
                foreach (var item in array)
                    items.Add(RedactNode(item));
                return items;
            case JsonValue value when value.TryGetValue<string>(out var text):
                return JsonValue.Create(Scrub(text));
            default:
                return node?.DeepClone();
        }
    }

    private static string BuildLog(IReadOnlyList<string> lines)
    {
        var kept = lines.Count > MaxLogLines ? lines.Skip(lines.Count - MaxLogLines) : lines;
        var text = string.Join(Environment.NewLine, kept.Select(Scrub));
        return text.Length == 0 ? "(no log lines)" + Environment.NewLine : text + Environment.NewLine;
    }

    /// <summary>The user name as a path segment: after a separator, and before another separator, a space, a quote or the end of the text (a folder named like the user can end a path).</summary>
    private static readonly Regex UserNameSegment = Environment.UserName.Length >= 3
        ? new Regex(@"(?<=[\\/])" + Regex.Escape(Environment.UserName) + @"(?=[\\/\s""']|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled)
        : new Regex(@"(?!)");

    /// <summary>The machine name as a whole word, wherever a log line or a setting names it.</summary>
    private static readonly Regex MachineNameWord = Environment.MachineName.Length >= 3
        ? new Regex(@"(?<![\w-])" + Regex.Escape(Environment.MachineName) + @"(?![\w-])", RegexOptions.IgnoreCase | RegexOptions.Compiled)
        : new Regex(@"(?!)");

    /// <summary>The log redaction (which also hides a UNC host), then the user name as a path segment (a path outside the profile folder can still name it) and the machine name.</summary>
    internal static string Scrub(string text)
    {
        text = LoggingService.Redact(text);
        text = UserNameSegment.Replace(text, "%USERNAME%");
        return MachineNameWord.Replace(text, "%COMPUTERNAME%");
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
