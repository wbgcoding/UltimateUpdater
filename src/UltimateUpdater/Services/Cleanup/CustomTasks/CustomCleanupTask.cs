using System.IO.Compression;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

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
    public CustomTaskFilterKind Filter { get; set; }
    public int AgeValue { get; set; }
    public CustomTaskAgeUnit AgeUnit { get; set; } = CustomTaskAgeUnit.Days;

    /// <summary>File name patterns separated by semicolons, for example <c>*.pdf;*.tmp</c>.</summary>
    public string NamePatterns { get; set; } = string.Empty;

    public long SizeBytes { get; set; }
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

    internal void Normalize()
    {
        AgeValue = Math.Clamp(AgeValue, 0, 100000);
        SizeBytes = Math.Max(SizeBytes, 0);
        if (!Enum.IsDefined(Filter))
            Filter = CustomTaskFilterKind.All;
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
