using System.IO.Compression;
using System.Text.Json.Serialization;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

/// <summary>The one-choice filter of a task saved by an older version. Only read to convert such a task: see <see cref="CustomCleanupTask.MigrateLegacyFilter"/>.</summary>
public enum CustomTaskFilterKind { All, OlderThan, NamePattern, LargerThan, SmallerThan }
public enum CustomTaskAgeUnit { Minutes, Hours, Days }
public enum CustomTaskAction { Delete, RecycleBin, Move }
public enum CustomTaskZipMode { None, PerFile, OneArchive }

public sealed class CustomCleanupTask
{
    private const string DefaultNamePattern = "{name}-{dd}-{MM}-{yyyy}";

    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string SourceFolder { get; set; } = string.Empty;
    public bool IncludeSubfolders { get; set; } = true;

    // The conditions are independent and combined with AND: a file is touched only when it meets every one that is set.
    // None set means every file in the folder.

    /// <summary>Only files last changed longer ago than this (in <see cref="AgeUnit"/>); null = no age condition.</summary>
    public int? AgeValue { get; set; }
    public CustomTaskAgeUnit AgeUnit { get; set; } = CustomTaskAgeUnit.Days;

    /// <summary>Only files whose name matches one of these patterns, separated by semicolons, for example <c>*.pdf;*.tmp</c>; empty = no name condition.</summary>
    public string NamePatterns { get; set; } = string.Empty;

    /// <summary>Only files bigger than this many bytes; null = no condition.</summary>
    public long? LargerThanBytes { get; set; }

    /// <summary>Only files smaller than this many bytes; null = no condition.</summary>
    public long? SmallerThanBytes { get; set; }

    /// <summary>Read from a file written before the conditions became combinable; <see cref="MigrateLegacyFilter"/> turns it into the fields above and clears it, so it is never written.</summary>
    [JsonPropertyName("filter"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CustomTaskFilterKind? LegacyFilter { get; set; }

    /// <summary>The size of the old single size filter, see <see cref="LegacyFilter"/>.</summary>
    [JsonPropertyName("sizeBytes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? LegacySizeBytes { get; set; }

    [JsonIgnore]
    public bool HasAge => AgeValue.HasValue;

    [JsonIgnore]
    public bool HasNamePatterns => !string.IsNullOrWhiteSpace(NamePatterns);

    [JsonIgnore]
    public bool HasLargerThan => LargerThanBytes.HasValue;

    [JsonIgnore]
    public bool HasSmallerThan => SmallerThanBytes.HasValue;

    /// <summary>True when at least one condition narrows the files down (false = the whole folder).</summary>
    [JsonIgnore]
    public bool IsFiltered => HasAge || HasNamePatterns || HasLargerThan || HasSmallerThan;
    public CustomTaskAction Action { get; set; } = CustomTaskAction.RecycleBin;
    public string? DestinationFolder { get; set; }
    public CustomTaskZipMode Zip { get; set; }
    public CompressionLevel CompressionLevel { get; set; } = CompressionLevel.Optimal;
    public string NamePattern { get; set; } = DefaultNamePattern;
    public bool RemoveEmptySubfolders { get; set; }

    /// <summary>Runs the task through the elevated helper, so a folder only administrators can change is reachable.
    /// Off by default. Never with the recycle bin, never in another account's profile.</summary>
    public bool RunElevated { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    internal CustomCleanupTask Copy() => (CustomCleanupTask)MemberwiseClone();

    /// <summary>
    /// Converts a task saved with the old single filter into conditions. <paramref name="fromOldFile"/>: the file predates the
    /// conditions, so a missing filter means "everything" and the old age value (always written, 0 when unused) must not
    /// become an age condition. Without it, only a task that still carries the old fields is converted.
    /// </summary>
    internal void MigrateLegacyFilter(bool fromOldFile = false)
    {
        if (!fromOldFile && LegacyFilter is null && LegacySizeBytes is null)
            return;

        var kind = LegacyFilter ?? CustomTaskFilterKind.All;
        var size = Math.Max(LegacySizeBytes ?? 0, 0);
        AgeValue = kind == CustomTaskFilterKind.OlderThan ? AgeValue ?? 0 : null;
        if (kind != CustomTaskFilterKind.NamePattern)
            NamePatterns = string.Empty;
        LargerThanBytes = kind == CustomTaskFilterKind.LargerThan ? size : null;
        SmallerThanBytes = kind == CustomTaskFilterKind.SmallerThan ? size : null;
        LegacyFilter = null;
        LegacySizeBytes = null;
    }

    internal void Normalize()
    {
        MigrateLegacyFilter();
        if (AgeValue is { } age)
            AgeValue = Math.Clamp(age, 0, 100000);
        if (LargerThanBytes is { } larger)
            LargerThanBytes = Math.Max(larger, 0);
        if (SmallerThanBytes is { } smaller)
            SmallerThanBytes = Math.Max(smaller, 0);
        if (!Enum.IsDefined(AgeUnit))
            AgeUnit = CustomTaskAgeUnit.Days;
        if (!Enum.IsDefined(Action))
            Action = CustomTaskAction.RecycleBin;
        if (!Enum.IsDefined(Zip))
            Zip = CustomTaskZipMode.None;
        if (!Enum.IsDefined(CompressionLevel))
            CompressionLevel = CompressionLevel.Optimal;
        Name ??= string.Empty;
        NamePatterns ??= string.Empty;
        NamePattern ??= DefaultNamePattern;
    }
}
