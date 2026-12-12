using System.IO;
using System.Text;
using System.Text.Json;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>One removed folder of a run: the path as the cleanup window showed it and the bytes the run credited to it.</summary>
public sealed record CleanupHistoryFolder(string Path, long Bytes)
{
    /// <summary>How many folders an area keeps.</summary>
    public const int MaxPerArea = 20;

    /// <summary>The biggest <see cref="MaxPerArea"/> of the given folders, biggest first; folders that freed nothing are left out.</summary>
    public static List<CleanupHistoryFolder> Top(IEnumerable<CleanupHistoryFolder> folders) =>
        folders.Where(f => f.Bytes > 0 && !string.IsNullOrEmpty(f.Path))
            .OrderByDescending(f => f.Bytes)
            .Take(MaxPerArea)
            .ToList();
}

/// <summary>What one area gave up during one run.</summary>
public sealed class CleanupHistoryArea
{
    public required string Id { get; set; }

    /// <summary>The resource key of the area's name, so the record follows the UI language.</summary>
    public required string TitleKey { get; set; }

    /// <summary>Formatting arguments for <see cref="TitleKey"/>, the same shape as
    /// <see cref="CleanupTarget.TitleArguments"/> (a per-drive defragmentation row's own drive display
    /// name). Empty for every ordinary, statically-titled target. Kept as data rather than baking the
    /// resolved text in, so the record still follows the UI language like every other area name here; a
    /// history file written before this field existed deserializes it as an empty list, same as before.</summary>
    public List<string> TitleArguments { get; set; } = [];

    public long FreedBytes { get; set; }
    public long SkippedBytes { get; set; }

    /// <summary>The refused share of <see cref="SkippedBytes"/>; zero in entries written before it existed.</summary>
    public long ProtectedBytes { get; set; }

    /// <summary>How long the area took from its start to its end, in milliseconds; null for an area that was not
    /// done and for entries written before this existed. The basis of <see cref="CleanupDurationEstimator"/>.</summary>
    public long? DurationMs { get; set; }

    /// <summary>How a system file or image check ended; null for every other area and for runs where the
    /// tool gave no verdict (and for files written before this existed).</summary>
    public RepairResult? RepairResult { get; set; }

    /// <summary>True when the area was not done (skipped for missing admin rights, ended by its time limit,
    /// failed or stopped). Such an area is listed apart from the cleaned ones and is not counted as
    /// cleaned; false in entries written before this existed.</summary>
    public bool NotDone { get; set; }

    /// <summary>The resource key of the sentence saying why the area was not done; null when no reason is
    /// known (a stopped run).</summary>
    public string? NoteKey { get; set; }

    /// <summary>Formatting arguments for <see cref="NoteKey"/>.</summary>
    public List<string> NoteArguments { get; set; } = [];

    /// <summary>The largest folders this run removed in the area (at most <see cref="CleanupHistoryFolder.MaxPerArea"/>, biggest first). Stored as plain paths in the user's own data file, like every other record here. Empty for areas without folders, for entries written before this existed and for entries whose lists the size guard dropped.</summary>
    public List<CleanupHistoryFolder> TopRemovedFolders { get; set; } = [];

    /// <summary>The NAME (never a path) of the backup this run made before it removed things: a registry backup file name, or a driver backup folder name. Set only for the areas that have a restore; null for every other area and for entries written before this existed.</summary>
    public string? BackupReference { get; set; }

    /// <summary>The leftover programs area only: the NAME (never a path) of the user quarantine folder the run moved folders into, so the history can put them back within the 14 days. Null for every other area and for entries written before this existed.</summary>
    public string? QuarantineUser { get; set; }

    /// <summary>The same for the machine quarantine folder (Program Files, ProgramData picks).</summary>
    public string? QuarantineMachine { get; set; }
}

/// <summary>One cleanup run.</summary>
public sealed class CleanupHistoryEntry
{
    public DateTimeOffset Timestamp { get; set; }
    public long FreedBytes { get; set; }
    public int SkippedFiles { get; set; }
    public long SkippedBytes { get; set; }

    /// <summary>True when the user stopped the run before it finished.</summary>
    public bool Stopped { get; set; }

    /// <summary>Who started the run when it was not the cleanup window (for example <c>cli</c> or
    /// <c>schedule:&lt;id&gt;</c>); null for a run from the window.</summary>
    public string? Origin { get; set; }

    /// <summary>Free bytes on the system drive right before the run; null in older records or when the drive could not be read.</summary>
    public long? FreeBefore { get; set; }

    /// <summary>Free bytes on the system drive when the run ended; null as <see cref="FreeBefore"/>.</summary>
    public long? FreeAfter { get; set; }

    public List<CleanupHistoryArea> Areas { get; set; } = [];
}

/// <summary>
/// What has been cleaned, and when. A cleanup is irreversible, so a record of what it removed is not a
/// nicety, it is the only way to answer "what happened to that folder" afterwards.
/// A whole file rather than the append-only JSONL the install history uses: this one is READ every time the
/// dialog opens and is bounded to the most recent runs, so rewriting it costs nothing and there is no
/// rotation to get wrong. Every failure is swallowed, losing the record of a cleanup must never break the
/// cleanup itself.
/// </summary>
public sealed class CleanupHistoryService
{
    /// <summary>Title keys of catalogue rows that no longer exist. Older history files still name them
    /// (<see cref="CleanupHistoryArea.TitleKey"/>), so the texts stay in the resource files and such a
    /// record keeps rendering in the user's language. "CleanupRegistryOrphans" was the merged registry row
    /// for App Paths, Shared DLLs, ActiveX/COM and Run entries.</summary>
    internal static readonly IReadOnlyList<string> CleanupHistoryLegacyTitles = ["CleanupRegistryOrphans"];

    /// <summary>Enough to cover months of ordinary use without the file ever needing attention.</summary>
    private const int MaxEntries = 50;

    /// <summary>Upper bound for the history file read back from disk.</summary>
    internal const long MaxFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly object _lock = new();
    private readonly string _path;
    private readonly LoggingService _logging;

    public CleanupHistoryService(LoggingService logging, string? path = null)
    {
        _logging = logging;
        _path = path ?? Path.Combine(AppPaths.DataDirectory, "cleanup-history.json");
    }

    /// <summary>Newest first, the order the dialog shows them in.</summary>
    public IReadOnlyList<CleanupHistoryEntry> Load()
    {
        lock (_lock)
        {
            try
            {
                return ReadEntries();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _logging.Warn($"The cleanup history could not be read: {ex.Message}");
                return [];
            }
        }
    }

    public void Append(CleanupHistoryEntry entry)
    {
        lock (_lock)
        {
            try
            {
                var entries = ReadForRewrite();
                entries.Insert(0, entry);

                if (entries.Count > MaxEntries)
                    entries = entries.Take(MaxEntries).ToList();

                SaveAtomic(entries);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logging.Warn($"The cleanup history could not be written: {ex.Message}");
            }
        }
    }

    private List<CleanupHistoryEntry> ReadEntries()
    {
        if (!File.Exists(_path))
            return [];

        // Fifty entries are a few tens of kilobytes; anything past the cap is not a history this app wrote,
        // and reading it whole would only spend memory. Oversize takes the same path as a parse failure.
        var text = AtomicFile.TryReadAllText(_path, MaxFileBytes);
        if (text is null)
        {
            if (!File.Exists(_path))
                return [];

            throw new JsonException($"The file is larger than {MaxFileBytes} bytes.");
        }

        var entries = JsonSerializer.Deserialize<List<CleanupHistoryEntry>>(text, JsonOptions);

        // A file that parses can still hold a null element or a null area list (hand-edited, half restored).
        return entries?
            .Where(e => e is not null)
            .Select(e =>
            {
                e.Areas ??= [];
                foreach (var area in e.Areas.Where(a => a is not null))
                {
                    area.TopRemovedFolders = area.TopRemovedFolders?.Where(f => f is { Path: not null }).ToList() ?? [];
                }

                return e;
            })
            .OrderByDescending(e => e.Timestamp)
            .ToList() ?? [];
    }

    /// <summary>
    /// The current entries for a rewrite of the file. A file that cannot be READ throws, so the rewrite is
    /// skipped instead of replacing the whole history with one entry. A file that reads but does not parse
    /// is moved aside first, so its runs stay recoverable by hand; if even that fails, this throws too.
    /// </summary>
    private List<CleanupHistoryEntry> ReadForRewrite()
    {
        try
        {
            return ReadEntries();
        }
        catch (JsonException ex)
        {
            var directory = Path.GetDirectoryName(_path) ?? string.Empty;
            // One fixed name, replaced each time: a second unreadable file within the same second no longer
            // makes the move throw and lose the new entry, and the copies never pile up.
            var aside = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(_path)}.corrupt.json");
            File.Move(_path, aside, overwrite: true);
            _logging.Warn($"The cleanup history could not be parsed ({ex.Message}); kept it as '{aside}' and started a new one.");
            return [];
        }
    }

    /// <summary>Removes one run by its timestamp, unique enough in practice (set from
    /// <see cref="DateTimeOffset.Now"/> at the moment a real run finishes) that two entries colliding is
    /// not a real risk. Silently does nothing if no entry matches, so a double-click cannot throw.</summary>
    public void Remove(DateTimeOffset timestamp)
    {
        lock (_lock)
        {
            try
            {
                var entries = ReadForRewrite();
                entries.RemoveAll(e => e.Timestamp == timestamp);
                SaveAtomic(entries);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logging.Warn($"The cleanup history entry could not be removed: {ex.Message}");
            }
        }
    }

    /// <summary>Same temp-file-then-move pattern as SettingsService/HistoryService: a crash or an AV lock
    /// mid-write must never truncate the only record of what a cleanup removed.</summary>
    private void SaveAtomic(List<CleanupHistoryEntry> entries)
    {
        AtomicFile.WriteAllText(_path, SerializeWithinLimit(entries));
    }

    /// <summary>
    /// The file text, kept below <see cref="MaxFileBytes"/> (a bigger file is refused on read and the whole history would be lost): while it is too big, the folder lists
    /// are dropped from the oldest entry first, newest last, so recent runs keep their proof the longest. Entry and area records stay.
    /// </summary>
    internal static string SerializeWithinLimit(List<CleanupHistoryEntry> entries)
    {
        var text = JsonSerializer.Serialize(entries, JsonOptions);
        for (var i = entries.Count - 1; i >= 0 && Encoding.UTF8.GetByteCount(text) > MaxFileBytes; i--)
        {
            // Entries are newest first, so the end of the list is the oldest.
            var dropped = false;
            foreach (var area in entries[i].Areas.Where(a => a.TopRemovedFolders.Count > 0))
            {
                area.TopRemovedFolders = [];
                dropped = true;
            }

            if (dropped)
                text = JsonSerializer.Serialize(entries, JsonOptions);
        }

        return text;
    }

    public void Clear()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_path))
                    File.Delete(_path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logging.Warn($"The cleanup history could not be cleared: {ex.Message}");
            }
        }
    }
}
