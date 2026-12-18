using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Services.Cleanup.LargeItems;

/// <summary>One saved entry: path, size and last change. Whether it may be removed is judged again when it is
/// loaded, never taken from the file.</summary>
internal sealed class StoredLargeItem
{
    public string Path { get; set; } = string.Empty;

    public long Bytes { get; set; }

    public DateTime LastWrite { get; set; }
}

/// <summary>What the last scan of one drive found, with the time it finished.</summary>
internal sealed class StoredDriveScan
{
    public DateTimeOffset ScannedAt { get; set; }

    public int Unreadable { get; set; }

    public List<StoredLargeItem> Files { get; set; } = [];

    public List<StoredLargeItem> Folders { get; set; } = [];

    internal static StoredDriveScan From(LargeItemReport report, DateTimeOffset scannedAt) => new()
    {
        ScannedAt = scannedAt,
        Unreadable = report.Unreadable,
        Files = report.Files.Select(Store).ToList(),
        Folders = report.Folders.Select(Store).ToList(),
    };

    private static StoredLargeItem Store(LargeItem item) =>
        new() { Path = item.Path, Bytes = item.Bytes, LastWrite = item.LastWrite };
}

/// <summary>The file's content: a version, so a later layout never reads an older one as its own.</summary>
internal sealed class StoredLargeItems
{
    public int Version { get; set; }

    /// <summary>Drive root (<c>C:\</c>) to its last scan.</summary>
    public Dictionary<string, StoredDriveScan> Drives { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The last storage usage scan of each drive, small and versioned JSON in the local data folder, so the window
/// opens with what was found before and says how old it is. A missing, oversized, unreadable or foreign-version
/// file reads as empty, and no call throws into its caller. The app writes it; nothing reads a path out of it
/// except to show it (every delete judges its target afresh).
/// </summary>
internal sealed class LargeItemsStore
{
    internal const string FileName = "storage-usage.json";
    internal const int FormatVersion = 1;
    internal const int MaxFileBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>One writer at a time inside this process.</summary>
    private static readonly object Gate = new();

    /// <summary>Test-only redirect; null in production.</summary>
    internal static string? PathOverride { get; set; }

    internal static string DefaultPath => Path.Combine(AppPaths.LocalDirectory, FileName);

    private readonly string _path;
    private readonly LoggingService _logging;

    /// <summary>Resolves its file in the constructor, so one built before a test redirect keeps the redirected path.</summary>
    public LargeItemsStore(LoggingService logging)
        : this(logging, PathOverride ?? DefaultPath)
    {
    }

    public LargeItemsStore(LoggingService logging, string path)
    {
        _logging = logging;
        _path = path;
    }

    /// <summary>Every saved drive scan; empty when there is none.</summary>
    public IReadOnlyDictionary<string, StoredDriveScan> Load()
    {
        lock (Gate)
            return Read().Drives;
    }

    /// <summary>Replaces the saved scan of <paramref name="root"/>, keeping the other drives'.</summary>
    public void Save(string root, StoredDriveScan scan)
    {
        lock (Gate)
        {
            var content = Read();
            content.Drives[root] = scan;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(content, JsonOptions));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logging.Warn($"The storage usage result could not be saved: {ex.Message}");
            }
        }
    }

    private StoredLargeItems Read()
    {
        var empty = new StoredLargeItems { Version = FormatVersion };
        try
        {
            if (!File.Exists(_path))
                return empty;

            var text = AtomicFile.TryReadAllText(_path, MaxFileBytes);
            if (text is null)
                return empty;

            var content = JsonSerializer.Deserialize<StoredLargeItems>(text, JsonOptions);
            if (content is null || content.Version != FormatVersion || content.Drives is null)
                return empty;

            // A hand-edited null must not reach a caller.
            content.Drives = new Dictionary<string, StoredDriveScan>(
                content.Drives.Where(drive => drive.Value is not null), StringComparer.OrdinalIgnoreCase);
            foreach (var scan in content.Drives.Values)
            {
                scan.Files = scan.Files?.Where(item => !string.IsNullOrWhiteSpace(item?.Path)).ToList() ?? [];
                scan.Folders = scan.Folders?.Where(item => !string.IsNullOrWhiteSpace(item?.Path)).ToList() ?? [];
            }

            return content;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logging.Warn($"{FileName} could not be read ({ex.Message}); starting without a last scan.");
            return empty;
        }
    }
}
