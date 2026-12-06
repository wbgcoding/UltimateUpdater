using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Services.Automation;

/// <summary>What <c>automation-state.json</c> holds.</summary>
public sealed class AutomationState
{
    /// <summary>Job id ("scan", "update", "cleanup-&lt;planId&gt;", "task-&lt;taskId&gt;", "startup-guard") → when it last ran.</summary>
    public Dictionary<string, DateTimeOffset> LastRun { get; set; } = [];

    /// <summary>Update keys (<c>source:id:availableVersion</c>) a message has already named, oldest first.</summary>
    public List<string> NotifiedUpdateKeys { get; set; } = [];

    /// <summary>Startup guard: how often an entry was switched back off.</summary>
    public Dictionary<string, int> GuardEnforcements { get; set; } = [];

    public DateTimeOffset? LastSkipNotice { get; set; }
}

/// <summary>
/// When each automation last ran, and which updates a message already named. Kept in its own small file so
/// "every 7 days" means seven days even when the app restarts daily. Every call reads the file fresh and a write
/// re-reads it first, so a run handed over from another copy sees the newest state; the GUI and a background
/// copy never run together (single-instance mutex), the re-read is only cheap insurance. A missing, oversized
/// or broken file reads as empty, and no call ever throws into its caller. Written by the app only, never by the
/// elevated worker.
/// </summary>
public sealed class AutomationStateStore
{
    internal const string FileName = "automation-state.json";
    internal const int MaxFileBytes = 1024 * 1024;
    internal const int MaxNotifiedKeys = 2000;
    internal const int MaxGuardEntries = 100;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>One writer at a time inside this process, whichever store instance it comes through.</summary>
    private static readonly object Gate = new();

    /// <summary>Test-only redirect, same shape as <see cref="Scan.ScanResultCache.PathOverride"/>; null in production.</summary>
    internal static string? PathOverride { get; set; }

    internal static string DefaultPath => Path.Combine(AppPaths.DataDirectory, FileName);

    internal static string EffectivePath => PathOverride ?? DefaultPath;

    private readonly string _path;
    private readonly LoggingService _logging;

    /// <summary>Resolves its file in the constructor, so one built before a test redirect keeps the redirected path.</summary>
    public AutomationStateStore(LoggingService logging)
        : this(logging, EffectivePath)
    {
    }

    public AutomationStateStore(LoggingService logging, string path)
    {
        _logging = logging;
        _path = path;
    }

    /// <summary>The current state; an empty one when the file is missing or unusable.</summary>
    public AutomationState Load()
    {
        lock (Gate)
            return ReadFile();
    }

    public DateTimeOffset? GetLastRun(string jobId) =>
        Load().LastRun.TryGetValue(jobId, out var when) ? when : null;

    public void SetLastRun(string jobId, DateTimeOffset when) => Update(state => state.LastRun[jobId] = when);

    public HashSet<string> LoadNotifiedKeys() => new(Load().NotifiedUpdateKeys, StringComparer.Ordinal);

    /// <summary>Adds keys, newest last; past <see cref="MaxNotifiedKeys"/> the oldest are dropped.</summary>
    public void AddNotifiedKeys(IEnumerable<string> keys) => Update(state =>
    {
        foreach (var key in keys)
        {
            state.NotifiedUpdateKeys.Remove(key);
            state.NotifiedUpdateKeys.Add(key);
        }

        if (state.NotifiedUpdateKeys.Count > MaxNotifiedKeys)
            state.NotifiedUpdateKeys.RemoveRange(0, state.NotifiedUpdateKeys.Count - MaxNotifiedKeys);
    });

    public int GetGuardEnforcements(string key) => Load().GuardEnforcements.GetValueOrDefault(key);

    public void RecordGuardEnforcement(string key) => Update(state =>
    {
        state.GuardEnforcements[key] = state.GuardEnforcements.GetValueOrDefault(key) + 1;
        while (state.GuardEnforcements.Count > MaxGuardEntries)
            state.GuardEnforcements.Remove(state.GuardEnforcements.Keys.First());
    });

    public void SetLastSkipNotice(DateTimeOffset when) => Update(state => state.LastSkipNotice = when);

    /// <summary>Read, change, write: all under the process gate, never throws.</summary>
    private void Update(Action<AutomationState> change)
    {
        lock (Gate)
        {
            var state = ReadFile();
            change(state);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(state, JsonOptions));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logging.Warn($"The automation state could not be saved: {ex.Message}");
            }
        }
    }

    private AutomationState ReadFile()
    {
        try
        {
            if (!File.Exists(_path))
                return new AutomationState();

            var text = AtomicFile.TryReadAllText(_path, MaxFileBytes);
            if (text is null)
            {
                _logging.Warn($"{FileName} is larger than {MaxFileBytes / 1024} KB; starting with an empty state.");
                return new AutomationState();
            }

            return Sanitize(JsonSerializer.Deserialize<AutomationState>(text, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logging.Warn($"{FileName} could not be read ({ex.Message}); starting with an empty state.");
            return new AutomationState();
        }
    }

    /// <summary>An explicit null in a hand-edited file must not reach a caller.</summary>
    private static AutomationState Sanitize(AutomationState? state)
    {
        state ??= new AutomationState();
        state.LastRun ??= [];
        state.NotifiedUpdateKeys ??= [];
        state.NotifiedUpdateKeys.RemoveAll(string.IsNullOrEmpty);
        state.GuardEnforcements ??= [];
        return state;
    }
}
